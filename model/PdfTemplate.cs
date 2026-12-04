using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using System;

namespace sma.plan
{
	// A PDF layout admins edit with the pdfme Designer, by name ("invoice").
	// The template is pdfme's own JSON, kept as text: the server only stores
	// it, and its shape is pdfme's to change. The API sends and receives it as
	// a JSON object (PdfTemplateFunctions), so the page never sees the text.
	// Without one, the page uses its built-in layout.
	internal class PdfTemplate : GeneralModel
	{
		public string Name { get; set; }

		public string TemplateJson { get; set; }

		public DateTime? UpdatedAt { get; set; }

		// The User who last saved it.
		[BsonRepresentation(BsonType.ObjectId)]
		public string UpdatedBy { get; set; }
	}
}
