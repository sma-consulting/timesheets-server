using MongoDB.Bson;
using MongoDB.Driver;
using System;
using System.Collections.Generic;
using System.Linq;

namespace sma.plan
{
	internal class InvoiceRepo : DatabaseRepo<Invoice>, IInvoiceRepo
	{
		// The last invoice number SMA used before this app, so the app's numbers
		// carry on from it rather than clash in Sage.
		private const string LastInvoiceNumberSetting = "LAST_INVOICE_NUMBER";

		private const int NumberAttempts = 5;

		public InvoiceRepo()
		{
			// No two invoices may share a number. Cosmos only builds a unique
			// index on an empty collection, so it's made here, before the first
			// invoice is saved.
			try
			{
				DBCollection.Indexes.CreateOne(new CreateIndexModel<Invoice>(
					Builders<Invoice>.IndexKeys.Ascending(i => i.Number),
					new CreateIndexOptions { Unique = true }));
			}
			catch (MongoException ex)
			{
				Console.WriteLine("Could not create the unique index on invoice numbers: " + ex.Message);
			}
		}

		// Saves a new invoice under the next number: one past the highest so far,
		// or past LAST_INVOICE_NUMBER while that's higher. Two invoices saved at
		// the same moment would pick the same number; the unique index turns the
		// second away, and it moves on to the one after.
		public Invoice CreateNumbered(Invoice invoice)
		{
			int.TryParse(Environment.GetEnvironmentVariable(LastInvoiceNumberSetting), out int lastBeforeApp);
			int next = Math.Max(HighestNumber(), lastBeforeApp) + 1;

			for (int attempt = 1; ; attempt++)
			{
				invoice.Number = next;
				invoice.Id = null;

				try
				{
					DBCollection.InsertOne(invoice);
					return Get(invoice.Id);
				}
				catch (MongoWriteException ex)
					when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey && attempt < NumberAttempts)
				{
					// Taken a moment ago by another save: the one after it, never
					// the same one again.
					Console.WriteLine("Invoice number " + next + " is taken; trying the next.");
					next = Math.Max(next, HighestNumber()) + 1;
				}
			}
		}

		// The highest invoice number so far; 0 with none. Read as plain documents
		// ({ Number: 1 }) rather than through a LINQ projection, which the driver
		// can send as an expression Cosmos doesn't evaluate as MongoDB does - on
		// the sandbox new invoices kept clashing with a number already taken.
		private int HighestNumber()
		{
			return DBCollection
				.Find(FilterDefinition<Invoice>.Empty)
				.Project<BsonDocument>(Builders<Invoice>.Projection.Include(i => i.Number).Exclude(i => i.Id))
				.ToList()
				.Select(d => d.TryGetValue(nameof(Invoice.Number), out BsonValue n) && n.IsNumeric ? n.ToInt32() : 0)
				.DefaultIfEmpty(0)
				.Max();
		}

		public List<Invoice> GetSummaries(IEnumerable<string>? projectIds, bool issuedOnly,
			DateOnly? from = null, DateOnly? to = null, bool includeOpen = false, string approverId = null)
		{
			var f = Builders<Invoice>.Filter;
			var filter = f.Empty;
			if (projectIds != null)
			{
				// Any of its projects; an older invoice has ProjectId alone.
				List<string> ids = ValidIds(projectIds);
				filter &= f.In(i => i.ProjectId, ids) | f.AnyIn(i => i.ProjectIds, ids);
			}
			if (issuedOnly)
			{
				var issued = f.Eq(i => i.Issued, true);
				filter &= approverId != null && ObjectId.TryParse(approverId, out _)
					? issued | f.ElemMatch(i => i.Approvals, a => a.ProjectManagerId == approverId)
					: issued;
			}

			// Still open: neither paid nor cancelled. Ne ("not true"), so an
			// invoice saved before those flags existed still counts as open.
			var open = f.Ne(i => i.Paid, true) & f.Ne(i => i.Cancelled, true);
			bool ranged = from != null || to != null;
			if (ranged)
			{
				var inRange = DateBetween(nameof(Invoice.Month), from, to);
				filter &= includeOpen ? f.Or(inRange, open) : inRange;
			}

			// Left out with a plain { field: 0 } projection, which Cosmos handles
			// as MongoDB does. They read back as empty lists.
			var withoutCopies = Builders<Invoice>.Projection
				.Exclude(i => i.TimeEntries)
				.Exclude(i => i.BilledAssignments)
				.Exclude(i => i.BilledRates)
				.Exclude(i => i.BilledTasks)
				.Exclude(i => i.BilledSubTasks)
				.Exclude(i => i.BilledExpenses);

			List<Invoice> found = DBCollection.Find(filter).SortBy(i => i.Id).Project<Invoice>(withoutCopies).ToList();
			if (!ranged)
			{
				return found;
			}

			// The exact range: the query narrows by month (see DateBetween).
			return found
				.Where(i => (from == null || i.Month >= from.Value) && (to == null || i.Month <= to.Value)
					|| (includeOpen && !i.Paid && !i.Cancelled))
				.ToList();
		}

		// Ne ("not true") rather than Eq false, so an invoice saved before
		// Cancelled existed still counts as not cancelled. An older invoice, with
		// no subprojects listed, bills all of its ProjectId.
		//
		// An invoice ends in its Month, so one billing any day from `from` on
		// has a Month from `from` on: the query narrows by that, and the exact
		// overlap is checked here.
		public List<Invoice> ActiveCovering(DateOnly from, DateOnly to, IEnumerable<string> projectIds,
			IEnumerable<string> projectTaskIds, string exceptId)
		{
			var f = Builders<Invoice>.Filter;
			var older = (f.Exists(i => i.ProjectTaskIds, false) | f.Size(i => i.ProjectTaskIds, 0))
				& f.In(i => i.ProjectId, ValidIds(projectIds));
			var filter = DateBetween(nameof(Invoice.Month), from, null)
				& f.Ne(i => i.Cancelled, true)
				& (f.AnyIn(i => i.ProjectTaskIds, projectTaskIds ?? Enumerable.Empty<string>()) | older);
			if (ObjectId.TryParse(exceptId, out _))
			{
				filter &= f.Ne(i => i.Id, exceptId);
			}

			var coverage = Builders<Invoice>.Projection
				.Include(i => i.Number)
				.Include(i => i.Month)
				.Include(i => i.PeriodStart)
				.Include(i => i.PeriodEnd)
				.Include(i => i.ProjectId)
				.Include(i => i.ProjectTaskIds);
			return DBCollection.Find(filter).Project<Invoice>(coverage).ToList()
				.Where(i => i.From() <= to && i.To() >= from)
				.ToList();
		}

		public Invoice FindNumber(string id)
		{
			if (!ObjectId.TryParse(id, out _))
			{
				return null;
			}
			var numberOnly = Builders<Invoice>.Projection
				.Include(i => i.Number)
				.Include(i => i.Month);
			return DBCollection.Find(i => i.Id == id).Project<Invoice>(numberOnly).FirstOrDefault();
		}

		public Invoice FindWorkCompleted(string id)
		{
			if (!ObjectId.TryParse(id, out _))
			{
				return null;
			}
			var notesOnly = Builders<Invoice>.Projection
				.Include(i => i.ProjectId)
				.Include(i => i.ProjectIds)
				.Include(i => i.Cancelled)
				.Include(i => i.WorkCompleted);
			return DBCollection.Find(i => i.Id == id).Project<Invoice>(notesOnly).FirstOrDefault();
		}

		// One update in the database: nothing else on the invoice is read or
		// written.
		public void SetApprovals(string id, List<InvoiceApproval> approvals)
		{
			DBCollection.UpdateOne(
				Builders<Invoice>.Filter.Eq(i => i.Id, id),
				Builders<Invoice>.Update.Set(i => i.Approvals, approvals));
		}

		// Only what's read is projected: number, and whether issued, paid or
		// cancelled.
		public List<Invoice> StatusesOf(IEnumerable<string> ids)
		{
			List<string> valid = ValidIds(ids).Distinct().ToList();
			if (valid.Count == 0)
			{
				return new List<Invoice>();
			}
			var only = Builders<Invoice>.Projection
				.Include(i => i.Number)
				.Include(i => i.Issued)
				.Include(i => i.Paid)
				.Include(i => i.Cancelled);
			return DBCollection.Find(Builders<Invoice>.Filter.In(i => i.Id, valid)).Project<Invoice>(only).ToList();
		}

		// Filtered in the database, only the ids read. Ne ("not true"), so an
		// invoice saved before those flags existed still counts as a draft.
		public HashSet<string> DraftIds(IEnumerable<string> ids)
		{
			List<string> valid = ValidIds(ids);
			if (valid.Count == 0)
			{
				return new HashSet<string>();
			}
			var f = Builders<Invoice>.Filter;
			return DBCollection
				.Find(f.In(i => i.Id, valid) & f.Ne(i => i.Issued, true) & f.Ne(i => i.Cancelled, true))
				.Project(Builders<Invoice>.Projection.Include(i => i.Id))
				.ToList()
				.Select(d => d["_id"].ToString())
				.ToHashSet();
		}

		// Counted in the database. Ne ("not true"), so an invoice saved before
		// those flags existed still counts.
		public long CountAwaitingApproval(string approverId)
		{
			if (!ObjectId.TryParse(approverId, out _))
			{
				return 0;
			}
			var f = Builders<Invoice>.Filter;
			return DBCollection.CountDocuments(
				f.Ne(i => i.Issued, true)
				& f.Ne(i => i.Cancelled, true)
				& f.ElemMatch(i => i.Approvals,
					a => a.ProjectManagerId == approverId && a.Status == InvoiceApproval.StatusRequested));
		}

		// One update in the database: nothing else on the invoice is read or
		// written.
		public void SetWorkCompleted(string id, List<InvoiceWorkNote> notes)
		{
			DBCollection.UpdateOne(
				Builders<Invoice>.Filter.Eq(i => i.Id, id),
				Builders<Invoice>.Update.Set(i => i.WorkCompleted, notes));
		}

		// The issued, not cancelled invoice that bills an expense, if any.
		public Invoice IssuedInvoiceBillingExpense(string expenseId)
		{
			if (string.IsNullOrWhiteSpace(expenseId))
			{
				return null;
			}

			var filter = Builders<Invoice>.Filter.Eq(i => i.Issued, true)
				& Builders<Invoice>.Filter.Eq(i => i.Cancelled, false)
				& Builders<Invoice>.Filter.ElemMatch(i => i.Lines, l => l.ExpenseId == expenseId);
			return DBCollection.Find(filter).FirstOrDefault();
		}
	}
}
