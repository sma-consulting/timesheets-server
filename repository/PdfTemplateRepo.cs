using MongoDB.Driver;

namespace sma.plan
{
	internal class PdfTemplateRepo : DatabaseRepo<PdfTemplate>, IPdfTemplateRepo
	{
		public PdfTemplate GetByName(string name)
		{
			var filter = Builders<PdfTemplate>.Filter.Eq(t => t.Name, name);
			return DBCollection.Find(filter).FirstOrDefault();
		}

		public PdfTemplate Save(PdfTemplate template)
		{
			PdfTemplate stored = GetByName(template.Name);
			if (stored == null)
			{
				template.Id = null;
				return Create(template);
			}
			template.Id = stored.Id;
			return Update(template).Item2;
		}

		public void DeleteByName(string name)
		{
			var filter = Builders<PdfTemplate>.Filter.Eq(t => t.Name, name);
			DBCollection.DeleteMany(filter);
		}
	}
}
