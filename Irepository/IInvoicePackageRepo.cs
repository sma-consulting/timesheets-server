using System;
using System.Collections.Generic;

namespace sma.plan
{
	internal interface IInvoicePackageRepo
	{
		InvoicePackage Create(InvoicePackage data);
		InvoicePackage Delete(string id);
		Tuple<InvoicePackage, InvoicePackage> Update(InvoicePackage data);

		// The package, or null if there's no such one.
		InvoicePackage Find(string id);

		// Every package, by name.
		List<InvoicePackage> GetByName();

		// Whether another package has the name, ignoring case and spaces at
		// either end. `exceptId` is the package being renamed.
		bool NameTaken(string name, string exceptId);

		// Makes the package the default, and the others not.
		void SetDefault(string id);

		// How many packages use each template, by template id.
		Dictionary<string, int> GetTemplateUse();

		// Sets every section using the template back to its default template.
		// Returns how many packages changed.
		long ClearTemplate(string templateId);
	}
}
