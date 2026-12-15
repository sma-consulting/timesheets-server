using MongoDB.Bson;
using MongoDB.Driver;
using System.Collections.Generic;
using System.Linq;

namespace sma.plan
{
	internal class InvoicePackageRepo : DatabaseRepo<InvoicePackage>, IInvoicePackageRepo
	{
		public List<InvoicePackage> GetByName()
		{
			// Sorted here: Cosmos only sorts on indexed fields, and a handful of
			// packages isn't worth an index.
			return DBCollection.Find(Builders<InvoicePackage>.Filter.Empty).ToList()
				.OrderBy(p => p.Name, System.StringComparer.Ordinal).ToList();
		}

		public bool NameTaken(string name, string exceptId)
		{
			var f = Builders<InvoicePackage>.Filter;
			var filter = TextIs(p => p.Name, name);
			if (!string.IsNullOrWhiteSpace(exceptId))
			{
				filter &= f.Ne(p => p.Id, exceptId);
			}
			return DBCollection.CountDocuments(filter, new CountOptions { Limit = 1 }) > 0;
		}

		// The others first, so for a moment there may be none, never two.
		public void SetDefault(string id)
		{
			var f = Builders<InvoicePackage>.Filter;
			DBCollection.UpdateMany(
				f.Ne(p => p.Id, id),
				Builders<InvoicePackage>.Update.Set(p => p.IsDefault, false));
			DBCollection.UpdateOne(
				f.Eq(p => p.Id, id),
				Builders<InvoicePackage>.Update.Set(p => p.IsDefault, true));
		}

		// A package counts once per template, however many sections use it.
		public Dictionary<string, int> GetTemplateUse()
		{
			return GetByName()
				.SelectMany(p => (p.Sections ?? new()).Select(s => s.TemplateId).Where(id => id != null).Distinct())
				.GroupBy(id => id)
				.ToDictionary(g => g.Key, g => g.Count());
		}

		public long ClearTemplate(string templateId)
		{
			List<string> ids = ValidIds(new[] { templateId });
			if (ids.Count == 0)
			{
				return 0;
			}
			var filter = Builders<InvoicePackage>.Filter.ElemMatch(
				p => p.Sections,
				Builders<InvoicePackageSection>.Filter.In(s => s.TemplateId, ids));
			var update = Builders<InvoicePackage>.Update.Set("Sections.$[s].TemplateId", (string)null);
			var options = new UpdateOptions
			{
				ArrayFilters = new[]
				{
					new BsonDocumentArrayFilterDefinition<BsonDocument>(
						new BsonDocument("s.TemplateId", new ObjectId(ids[0]))),
				},
			};
			return DBCollection.UpdateMany(filter, update, options).ModifiedCount;
		}
	}
}
