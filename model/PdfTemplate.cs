using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using System;

namespace sma.plan
{
	// A PDF layout admins edit with the pdfme Designer. Each has a type - the
	// kind of document it lays out: "invoice" for the invoice page, "details"
	// for the direct labour breakdown, "progress" for the monthly progress
	// report, "expenses" for the expense report - and a name to choose it by.
	// Invoice packages pick the template each of their sections uses
	// (InvoicePackageSection.TemplateId); a section without one uses its
	// type's default (IsDefault, at most one per type), and without a default
	// the page's built-in layout applies.
	//
	// The template is pdfme's own JSON, kept as text: the server only stores
	// it, and its shape is pdfme's to change. The API sends and receives it as
	// a JSON object (PdfTemplateFunctions).
	internal class PdfTemplate : GeneralModel
	{
		public const string TypeInvoice = "invoice";

		// The direct labour breakdown after the invoice page: hours by task and
		// person, one per project on the invoice.
		public const string TypeDetails = "details";

		// The monthly progress report: where the budget stands, what's owed, and
		// the work completed in the period.
		public const string TypeProgress = "progress";

		// The expense report: the billable claims by type, then their receipts.
		public const string TypeExpenses = "expenses";

		public static readonly string[] Types = { TypeInvoice, TypeDetails, TypeProgress, TypeExpenses };

		public const int MaxNameLength = 80;

		public string Name { get; set; }

		// One of Types.
		public string Type { get; set; }

		public string TemplateJson { get; set; }

		// Its type's default. PdfTemplateRepo.SetDefault keeps it to one.
		public bool IsDefault { get; set; }

		public DateTime? UpdatedAt { get; set; }

		// The User who last saved it.
		[BsonRepresentation(BsonType.ObjectId)]
		public string UpdatedBy { get; set; }
	}
}
