using MongoDB.Bson;
using MongoDB.Driver;
using System;
using System.Collections.Generic;
using System.Linq;

namespace sma.plan
{
	internal class MonthReviewRepo : DatabaseRepo<MonthReview>, IMonthReviewRepo
	{
		public void RecordCompletion(string month, MonthReviewCompletion completion)
		{
			var update = Builders<MonthReview>.Update
				.SetOnInsert(r => r.Month, month)
				.Set(r => r.CompletedBy, completion.By)
				.Set(r => r.CompletedAt, completion.At)
				.Push(r => r.Completions, completion);
			DBCollection.UpdateOne(r => r.Month == month, update, new UpdateOptions { IsUpsert = true });
		}
	}

	internal class PendingReviewRepo : DatabaseRepo<PendingReview>, IPendingReviewRepo
	{
		public HashSet<string> ProjectsWithReview(string month, IEnumerable<string> projectIds)
		{
			var filter = Builders<PendingReview>.Filter.Eq(r => r.Month, month)
				& Builders<PendingReview>.Filter.In(r => r.ProjectId, ValidIds(projectIds));
			var only = Builders<PendingReview>.Projection.Include(r => r.ProjectId);
			return DBCollection.Find(filter).Project<PendingReview>(only).ToList()
				.Select(r => r.ProjectId)
				.ToHashSet();
		}

		public void InsertMany(List<PendingReview> reviews)
		{
			if (reviews.Count > 0)
			{
				DBCollection.InsertMany(reviews);
			}
		}

		public List<PendingReview> ForProjects(IEnumerable<string> projectIds, string sinceMonth)
		{
			List<string> ids = (projectIds ?? Enumerable.Empty<string>()).Where(id => ObjectId.TryParse(id, out _)).ToList();
			if (ids.Count == 0)
			{
				return new List<PendingReview>();
			}
			var f = Builders<PendingReview>.Filter;
			var filter = f.In(r => r.ProjectId, ids)
				& (f.Eq(r => r.Status, PendingReview.StatusPending)
					| (f.Eq(r => r.Status, PendingReview.StatusApproved)
						& f.Ne(r => r.InvoiceId, null)
						& f.Gte(r => r.Month, sinceMonth)));
			return DBCollection.Find(filter)
				.Project<PendingReview>(Builders<PendingReview>.Projection.Exclude(r => r.Fingerprint).Exclude(r => r.History).Exclude(r => r.Counted))
				.ToList()
				.OrderBy(r => r.Status == PendingReview.StatusPending ? 0 : 1)
				.ThenByDescending(r => r.Month, StringComparer.Ordinal)
				.ToList();
		}

		public bool IsApproved(string projectId, string month)
		{
			if (!ObjectId.TryParse(projectId, out _))
			{
				return false;
			}
			var f = Builders<PendingReview>.Filter;
			return DBCollection.CountDocuments(
				f.Eq(r => r.ProjectId, projectId) & f.Eq(r => r.Month, month) & f.Eq(r => r.Status, PendingReview.StatusApproved),
				new CountOptions { Limit = 1 }) > 0;
		}

		public bool AnyApprovedBefore(IEnumerable<string> projectIds, string beforeMonth)
		{
			List<string> ids = (projectIds ?? Enumerable.Empty<string>()).Where(id => ObjectId.TryParse(id, out _)).ToList();
			if (ids.Count == 0)
			{
				return false;
			}
			var f = Builders<PendingReview>.Filter;
			return DBCollection.CountDocuments(
				f.In(r => r.ProjectId, ids) & f.Eq(r => r.Status, PendingReview.StatusApproved) & f.Lt(r => r.Month, beforeMonth),
				new CountOptions { Limit = 1 }) > 0;
		}

		public List<PendingReview> ApprovedForProjects(IEnumerable<string> projectIds, string fromMonth, string beforeMonth)
		{
			List<string> ids = (projectIds ?? Enumerable.Empty<string>()).Where(id => ObjectId.TryParse(id, out _)).ToList();
			if (ids.Count == 0)
			{
				return new List<PendingReview>();
			}
			var f = Builders<PendingReview>.Filter;
			var filter = f.In(r => r.ProjectId, ids)
				& f.Eq(r => r.Status, PendingReview.StatusApproved)
				& f.Gte(r => r.Month, fromMonth)
				& f.Lt(r => r.Month, beforeMonth);
			return DBCollection.Find(filter)
				.Project<PendingReview>(Builders<PendingReview>.Projection.Exclude(r => r.Fingerprint).Exclude(r => r.History).Exclude(r => r.Counted))
				.SortByDescending(r => r.Month)
				.ToList();
		}

		public bool Regenerate(string id, ReviewTotals totals, string fingerprint, string by, DateTime at,
			List<ReviewEntrySnap> counted, ReviewEvent happened, int repeatOf)
		{
			if (!ObjectId.TryParse(id, out _))
			{
				return false;
			}
			var filter = Builders<PendingReview>.Filter.Eq(r => r.Id, id)
				& Builders<PendingReview>.Filter.Eq(r => r.Status, PendingReview.StatusPending);
			var update = Builders<PendingReview>.Update
				.Set(r => r.Totals, totals)
				.Set(r => r.Fingerprint, fingerprint)
				.Set(r => r.RegeneratedBy, by)
				.Set(r => r.RegeneratedAt, at)
				.Set(r => r.Counted, counted);
			// A Regenerate that changed nothing, after another: counted on that
			// one rather than listed again.
			update = repeatOf >= 0
				? update.Set("History." + repeatOf + ".Times", happened.Times).Set("History." + repeatOf + ".At", at).Set("History." + repeatOf + ".By", ObjectId.TryParse(by, out ObjectId byId) ? (BsonValue)byId : BsonNull.Value)
				: update.Push(r => r.History, happened);
			return DBCollection.UpdateOne(filter, update).MatchedCount > 0;
		}


		public bool Approve(string id, string by, DateTime at, ReviewChanges changes, string note, string workCompleted, ReviewEvent happened)
		{
			if (!ObjectId.TryParse(id, out _))
			{
				return false;
			}
			var filter = Builders<PendingReview>.Filter.Eq(r => r.Id, id)
				& Builders<PendingReview>.Filter.Eq(r => r.Status, PendingReview.StatusPending);
			var update = Builders<PendingReview>.Update
				.Set(r => r.Status, PendingReview.StatusApproved)
				.Set(r => r.ApprovedBy, by)
				.Set(r => r.ApprovedAt, at)
				.Set(r => r.ApprovalChanges, changes)
				.Set(r => r.ApprovalNote, note)
				.Set(r => r.WorkCompleted, workCompleted)
				.Push(r => r.History, happened);
			return DBCollection.UpdateOne(filter, update).MatchedCount > 0;
		}

		public void SetInvoice(string id, string invoiceId)
		{
			DBCollection.UpdateOne(
				Builders<PendingReview>.Filter.Eq(r => r.Id, id),
				Builders<PendingReview>.Update.Set(r => r.InvoiceId, invoiceId));
		}

		public bool SendBack(string id, string invoiceId, string by, DateTime at, string note, ReviewEvent happened)
		{
			if (!ObjectId.TryParse(id, out _))
			{
				return false;
			}
			var filter = Builders<PendingReview>.Filter.Eq(r => r.Id, id)
				& Builders<PendingReview>.Filter.Eq(r => r.Status, PendingReview.StatusApproved)
				& Builders<PendingReview>.Filter.Eq(r => r.InvoiceId, invoiceId);
			var update = Builders<PendingReview>.Update
				.Set(r => r.Status, PendingReview.StatusPending)
				.Set(r => r.ApprovedBy, (string)null)
				.Set(r => r.ApprovedAt, (DateTime?)null)
				.Set(r => r.InvoiceId, (string)null)
				.Set(r => r.SentBackBy, by)
				.Set(r => r.SentBackAt, at)
				.Set(r => r.SentBackNote, note)
				.Set(r => r.UnapprovedBy, (string)null)
				.Set(r => r.UnapprovedAt, (DateTime?)null)
				.Set(r => r.UnapprovedNote, (string)null)
				.Push(r => r.History, happened);
			return DBCollection.UpdateOne(filter, update).MatchedCount > 0;
		}

		public bool Unapprove(string id, string invoiceId, string by, DateTime at, string note, ReviewEvent happened)
		{
			if (!ObjectId.TryParse(id, out _))
			{
				return false;
			}
			var filter = Builders<PendingReview>.Filter.Eq(r => r.Id, id)
				& Builders<PendingReview>.Filter.Eq(r => r.Status, PendingReview.StatusApproved)
				& Builders<PendingReview>.Filter.Eq(r => r.InvoiceId, invoiceId)
				& Builders<PendingReview>.Filter.Eq(r => r.UnapprovedAt, null);
			var update = Builders<PendingReview>.Update
				.Set(r => r.UnapprovedBy, by)
				.Set(r => r.UnapprovedAt, at)
				.Set(r => r.UnapprovedNote, note)
				.Push(r => r.History, happened);
			return DBCollection.UpdateOne(filter, update).MatchedCount > 0;
		}

		public bool Reapprove(string id, string invoiceId, ReviewEvent happened)
		{
			if (!ObjectId.TryParse(id, out _))
			{
				return false;
			}
			var filter = Builders<PendingReview>.Filter.Eq(r => r.Id, id)
				& Builders<PendingReview>.Filter.Eq(r => r.Status, PendingReview.StatusApproved)
				& Builders<PendingReview>.Filter.Eq(r => r.InvoiceId, invoiceId);
			var update = Builders<PendingReview>.Update
				.Set(r => r.UnapprovedBy, (string)null)
				.Set(r => r.UnapprovedAt, (DateTime?)null)
				.Set(r => r.UnapprovedNote, (string)null)
				.Push(r => r.History, happened);
			return DBCollection.UpdateOne(filter, update).MatchedCount > 0;
		}
	}
}
