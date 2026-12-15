using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using System;
using System.Collections.Generic;

namespace sma.plan
{
	// A named setup for a project's invoice PDF (e.g. "AECom Invoice"): the
	// PDF's sections, in order, each included or not and with the template it
	// is laid out with. Projects pick one (Project.InvoicePackageId); a project
	// without one uses the default package (IsDefault, at most one), and
	// without a default the page's built-in package applies ($ info only).
	internal class InvoicePackage : GeneralModel
	{
		public const int MaxNameLength = 80;

		public string Name { get; set; }

		// In the order they appear in the PDF. Each kind at most once, and
		// always the $ info section, included (InvoicePackageFunctions).
		public List<InvoicePackageSection> Sections { get; set; } = new();

		// The default package. InvoicePackageRepo.SetDefault keeps it to one.
		public bool IsDefault { get; set; }

		public DateTime? UpdatedAt { get; set; }

		// The User who last saved it.
		[BsonRepresentation(BsonType.ObjectId)]
		public string UpdatedBy { get; set; }
	}

	// One section of an invoice package's PDF.
	internal class InvoicePackageSection
	{
		// The invoice page itself; always included.
		public const string KindInfo = "info";

		// The direct labour breakdown: hours by task and person.
		public const string KindDetails = "details";

		// The monthly progress report.
		public const string KindProgress = "progress";

		// The expense report and the receipts of the expenses billed.
		public const string KindExpenses = "expenses";

		// Packages saved before "other" was removed may still hold an "other"
		// section; the app leaves it out, and a save no longer accepts it.
		public static readonly string[] Kinds = { KindInfo, KindDetails, KindProgress, KindExpenses };

		// The template type each kind is laid out with (PdfTemplate.Type):
		// one for every kind in Kinds.
		public static readonly Dictionary<string, string> TemplateTypes = new()
		{
			[KindInfo] = PdfTemplate.TypeInvoice,
			[KindDetails] = PdfTemplate.TypeDetails,
			[KindProgress] = PdfTemplate.TypeProgress,
			[KindExpenses] = PdfTemplate.TypeExpenses,
		};

		// One of Kinds.
		public string Kind { get; set; }

		public bool Included { get; set; }

		// The PdfTemplate it's laid out with; null for its type's default.
		// Deleting the template sets it back to null (PdfTemplateFunctions).
		[BsonRepresentation(BsonType.ObjectId)]
		public string TemplateId { get; set; }
	}
}
