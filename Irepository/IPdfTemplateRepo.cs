using System;
using System.Collections.Generic;

namespace sma.plan
{
	internal interface IPdfTemplateRepo
	{
		PdfTemplate Create(PdfTemplate data);
		PdfTemplate Delete(string id);
		Tuple<PdfTemplate, PdfTemplate> Update(PdfTemplate data);

		// The template, or null if there's no such one.
		PdfTemplate Find(string id);

		// A type's templates by name, without their JSON.
		List<PdfTemplate> GetByType(string type);

		// Whether another template of the type has the name, ignoring case and
		// spaces at either end. `exceptId` is the template being renamed.
		bool NameTaken(string type, string name, string exceptId);

		// Makes the template its type's default, and the type's others not.
		void SetDefault(string id, string type);
	}
}
