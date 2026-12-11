using System.Collections.Generic;

namespace sma.plan
{
	// How a draft invoice is checked and filled in before it's saved: the New
	// invoice page's (InvoiceFunctions) and a PM's approved review's
	// (ReviewFunctions) alike. See InvoiceDraftService.
	internal interface IInvoiceDraftService
	{
		// A new invoice as sent, checked and made ready to save as a draft by
		// `by` (a user id): what it bills, its period and dates, and the time
		// entries it bills; everything else the server sets is reset. Returns
		// why it can't be saved, or null. `alreadyInvoiced` says the reason is
		// that another invoice already bills some of it for those days.
		string PrepareNew(Invoice invoice, string by, out bool alreadyInvoiced);

		// The parts of that an edited draft goes through too.
		string Validate(Invoice invoice);
		string SetDates(Invoice invoice);
		List<UserTimeEntry> TimeEntriesFor(Invoice invoice);
		void ClearBilledProject(Invoice invoice);
	}
}
