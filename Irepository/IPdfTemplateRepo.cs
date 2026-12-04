namespace sma.plan
{
	internal interface IPdfTemplateRepo
	{
		// The template with the name, or null if none is saved.
		PdfTemplate GetByName(string name);

		// Creates the template with its name, or replaces it.
		PdfTemplate Save(PdfTemplate template);

		// Removes the template with the name, if there is one.
		void DeleteByName(string name);
	}
}
