
using MongoDB.Driver;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace sma.plan
{
	internal class ProjectRepo : DatabaseRepo<Project>, IProjectRepo
	{
		public List<Project> GetByIds(IEnumerable<string> ids)
		{
			var filter = Builders<Project>.Filter.In(p => p.Id, ValidIds(ids));
			return DBCollection.Find(filter).SortBy(p => p.Id).ToList();
		}

		public List<Project> GetRateListsOf(IEnumerable<string> ids)
		{
			var filter = Builders<Project>.Filter.In(p => p.Id, ValidIds(ids));
			var projection = Builders<Project>.Projection.Include(p => p.RateListId);
			return DBCollection.Find(filter).Project<Project>(projection).ToList();
		}

		// Just the ids read, not the projects.
		private static readonly ProjectionDefinition<Project> IdOnly = Builders<Project>.Projection.Include(p => p.Id);

		public HashSet<string> IdsManagedBy(string teamMemberId)
		{
			var filter = Builders<Project>.Filter.In(p => p.ProjectManagerId, ValidIds(new[] { teamMemberId }));
			return DBCollection.Find(filter).Project<Project>(IdOnly).ToList().Select(p => p.Id).ToHashSet();
		}

		public long CountByCustomer(string customerId)
		{
			var filter = Builders<Project>.Filter.In(p => p.CustomerId, ValidIds(new[] { customerId }));
			return DBCollection.CountDocuments(filter);
		}

		// Eq true: projects saved before the field existed don't have it, and
		// aren't paid time off.
		public HashSet<string> IdsPaidTimeOff()
		{
			var filter = Builders<Project>.Filter.Eq(p => p.PaidTimeOff, true);
			return DBCollection.Find(filter).Project<Project>(IdOnly).ToList().Select(p => p.Id).ToHashSet();
		}

		public List<Project> GetRateListUse()
		{
			var filter = Builders<Project>.Filter.Ne(p => p.RateListId, null);
			var projection = Builders<Project>.Projection
				.Include(p => p.Name)
				.Include(p => p.FundingCode)
				.Include(p => p.RateListId);
			return DBCollection.Find(filter).Project<Project>(projection).ToList();
		}

		public bool SetRateList(string projectId, string rateListId)
		{
			var filter = Builders<Project>.Filter.In(p => p.Id, ValidIds(new[] { projectId }));
			return DBCollection.UpdateOne(filter, Builders<Project>.Update.Set(p => p.RateListId, rateListId)).MatchedCount > 0;
		}

		public long CountByRateList(string rateListId)
		{
			var filter = Builders<Project>.Filter.In(p => p.RateListId, ValidIds(new[] { rateListId }));
			return DBCollection.CountDocuments(filter);
		}

		public List<Project> GetInvoiceTemplateUse()
		{
			var filter = Builders<Project>.Filter.Ne(p => p.InvoiceTemplateId, null);
			var projection = Builders<Project>.Projection.Include(p => p.InvoiceTemplateId);
			return DBCollection.Find(filter).Project<Project>(projection).ToList();
		}

		public long ClearInvoiceTemplate(string templateId)
		{
			var filter = Builders<Project>.Filter.In(p => p.InvoiceTemplateId, ValidIds(new[] { templateId }));
			return DBCollection.UpdateMany(filter, Builders<Project>.Update.Set(p => p.InvoiceTemplateId, null)).ModifiedCount;
		}
	}
}
