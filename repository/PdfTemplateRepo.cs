using MongoDB.Driver;
using System.Collections.Generic;
using System.Linq;

namespace sma.plan
{
	internal class PdfTemplateRepo : DatabaseRepo<PdfTemplate>, IPdfTemplateRepo
	{
		public List<PdfTemplate> GetByType(string type)
		{
			var filter = Builders<PdfTemplate>.Filter.Eq(t => t.Type, type);
			var withoutJson = Builders<PdfTemplate>.Projection.Exclude(t => t.TemplateJson);
			// Sorted here: Cosmos only sorts on indexed fields, and a handful of
			// templates isn't worth an index.
			return DBCollection.Find(filter).Project<PdfTemplate>(withoutJson).ToList()
				.OrderBy(t => t.Name, System.StringComparer.Ordinal).ToList();
		}

		public bool NameTaken(string type, string name, string exceptId)
		{
			var f = Builders<PdfTemplate>.Filter;
			var filter = f.Eq(t => t.Type, type) & TextIs(t => t.Name, name);
			if (!string.IsNullOrWhiteSpace(exceptId))
			{
				filter &= f.Ne(t => t.Id, exceptId);
			}
			return DBCollection.CountDocuments(filter, new CountOptions { Limit = 1 }) > 0;
		}

		// The others first, so for a moment there may be none, never two.
		public void SetDefault(string id, string type)
		{
			var f = Builders<PdfTemplate>.Filter;
			DBCollection.UpdateMany(
				f.Eq(t => t.Type, type) & f.Ne(t => t.Id, id),
				Builders<PdfTemplate>.Update.Set(t => t.IsDefault, false));
			DBCollection.UpdateOne(
				f.Eq(t => t.Id, id),
				Builders<PdfTemplate>.Update.Set(t => t.IsDefault, true));
		}
	}
}
