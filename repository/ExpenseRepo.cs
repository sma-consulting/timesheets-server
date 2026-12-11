using MongoDB.Bson;
using MongoDB.Driver;
using System;
using System.Collections.Generic;
using System.Linq;

namespace sma.plan
{
	internal class ExpenseRepo : DatabaseRepo<Expense>, IExpenseRepo
	{
		public List<Expense> GetByIds(IEnumerable<string> ids)
		{
			var filter = Builders<Expense>.Filter.In(e => e.Id, ValidIds(ids));
			return DBCollection.Find(filter).SortBy(e => e.Id).ToList();
		}

		public List<Expense> GetFiltered(string? teamMemberId, string? projectId, DateOnly? from, DateOnly? to, string? status = null)
		{
			var f = Builders<Expense>.Filter;
			var filter = DateBetween(nameof(Expense.Date), from, to);
			if (status != null)
			{
				filter &= f.Eq(e => e.Status, status);
			}

			foreach ((string id, bool isMember) in new[] { (teamMemberId, true), (projectId, false) })
			{
				if (id == null)
				{
					continue;
				}
				// An id that isn't an ObjectId can't match, and would throw in a filter.
				if (!ObjectId.TryParse(id, out _))
				{
					return new List<Expense>();
				}
				filter &= isMember ? f.Eq(e => e.TeamMemberId, id) : f.Eq(e => e.ProjectId, id);
			}

			// The exact range: the query narrows by month (see DateBetween).
			return DBCollection.Find(filter).SortBy(e => e.Id).ToList()
				.Where(e => (from == null || e.Date >= from.Value) && (to == null || e.Date <= to.Value))
				.ToList();
		}

		public List<Expense> GetForReport(IEnumerable<string>? projectIds, DateOnly from, DateOnly to)
		{
			var f = Builders<Expense>.Filter;
			var filter = DateBetween(nameof(Expense.Date), from, to) & f.Ne(e => e.Status, Expense.StatusRejected);
			if (projectIds != null)
			{
				filter &= f.In(e => e.ProjectId, ValidIds(projectIds));
			}
			var adding = Builders<Expense>.Projection
				.Include(e => e.TeamMemberId)
				.Include(e => e.ProjectId)
				.Include(e => e.Category)
				.Include(e => e.Date)
				.Include(e => e.Amount)
				.Include(e => e.Status)
				.Include(e => e.Billable)
				.Include(e => e.Reimbursable)
				.Include(e => e.Invoiced);

			// The exact range: the query narrows by month (see DateBetween).
			return DBCollection.Find(filter).Project<Expense>(adding).ToList()
				.Where(e => e.Date >= from && e.Date <= to)
				.ToList();
		}

		// The flags are matched with Ne ("not equal") rather than Eq: an expense
		// saved before a flag existed has no such field, and C# reads it back as
		// the property's default. So "not true" is what false means here.
		public List<Expense> GetUninvoicedBillable(IEnumerable<string>? projectIds)
		{
			var filter = Builders<Expense>.Filter.Eq(e => e.Status, Expense.StatusApproved)
				& Builders<Expense>.Filter.Eq(e => e.Billable, true)
				& Builders<Expense>.Filter.Ne(e => e.Invoiced, true);

			if (projectIds != null)
			{
				filter &= Builders<Expense>.Filter.In(e => e.ProjectId, ValidIds(projectIds));
			}

			return DBCollection.Find(filter).SortBy(e => e.Id).ToList();
		}

		// Reimbursable defaults to true in C#, so an expense without the field is
		// reimbursable: "not false".
		public List<Expense> GetAwaitingReimbursement()
		{
			var filter = Builders<Expense>.Filter.Eq(e => e.Status, Expense.StatusApproved)
				& Builders<Expense>.Filter.Ne(e => e.Reimbursable, false)
				& Builders<Expense>.Filter.Ne(e => e.Reimbursed, true);
			return DBCollection.Find(filter).SortBy(e => e.Id).ToList();
		}

		// A project's approved expenses, dated from/to (inclusive, each null to
		// leave it open), with only what adding them up needs: the amount,
		// whether it's billable, the subproject and the date.
		public List<Expense> GetApprovedAmounts(string projectId, DateOnly? from = null, DateOnly? to = null)
		{
			if (!ObjectId.TryParse(projectId, out _))
			{
				return new List<Expense>();
			}
			var filter = DateBetween(nameof(Expense.Date), from, to)
				& Builders<Expense>.Filter.Eq(e => e.ProjectId, projectId)
				& Builders<Expense>.Filter.Eq(e => e.Status, Expense.StatusApproved);
			var only = Builders<Expense>.Projection
				.Include(e => e.Amount)
				.Include(e => e.Billable)
				.Include(e => e.ProjectTaskId)
				.Include(e => e.Date);
			// The exact range: the query narrows by month (see DateBetween).
			return DBCollection.Find(filter).Project<Expense>(only).ToList()
				.Where(e => (from == null || e.Date >= from.Value) && (to == null || e.Date <= to.Value))
				.ToList();
		}

		public List<Expense> GetApprovedAmountsBetween(DateOnly from, DateOnly to)
		{
			var filter = DateBetween(nameof(Expense.Date), from, to)
				& Builders<Expense>.Filter.Eq(e => e.Status, Expense.StatusApproved);
			var only = Builders<Expense>.Projection
				.Include(e => e.ProjectId)
				.Include(e => e.Amount)
				.Include(e => e.Billable)
				.Include(e => e.Date);
			// The exact range: the query narrows by month (see DateBetween).
			return DBCollection.Find(filter).Project<Expense>(only).ToList()
				.Where(e => e.Date >= from && e.Date <= to)
				.ToList();
		}

		public long CountByStatus(string status)
		{
			return DBCollection.CountDocuments(Builders<Expense>.Filter.Eq(e => e.Status, status));
		}

		public List<Expense> GetByReimbursementBatch(string batchId)
		{
			if (!ObjectId.TryParse(batchId, out _))
			{
				return new List<Expense>();
			}

			var filter = Builders<Expense>.Filter.Eq(e => e.ReimbursementBatchId, batchId);
			return DBCollection.Find(filter).SortBy(e => e.Id).ToList();
		}
	}
}
