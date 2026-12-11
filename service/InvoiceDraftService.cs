using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace sma.plan
{
	// The rules a draft invoice is saved by, whoever makes it: an admin on the
	// New invoice page, or a PM approving their month's review. The page sends
	// the invoice as built; the server alone sets what it bills, its period
	// and dates, who created it and when, its status, and the time entries it
	// bills, whatever the request says.
	internal class InvoiceDraftService : IInvoiceDraftService
	{
		private readonly IInvoiceRepo _invoiceRepo;
		private readonly IProjectRepo _projectRepo;
		private readonly ITimeEntryRepo _timeEntryRepo;
		private readonly IProjectTaskRepo _taskRepo;

		public InvoiceDraftService(
			IInvoiceRepo invoiceRepo,
			IProjectRepo projectRepo,
			ITimeEntryRepo timeEntryRepo,
			IProjectTaskRepo taskRepo)
		{
			_invoiceRepo = invoiceRepo;
			_projectRepo = projectRepo;
			_timeEntryRepo = timeEntryRepo;
			_taskRepo = taskRepo;
		}

		public string PrepareNew(Invoice invoice, string by, out bool alreadyInvoiced)
		{
			alreadyInvoiced = false;
			string invalid = Validate(invoice);
			if (invalid != null)
			{
				return invalid;
			}
			invalid = ResolveProjects(invoice, out List<ProjectTask> subprojects);
			if (invalid != null)
			{
				return invalid;
			}

			invoice.Month = LastDayOf(invoice.Month);
			invalid = SetPeriod(invoice) ?? SetDates(invoice);
			if (invalid != null)
			{
				return invalid;
			}
			invalid = AlreadyInvoiced(invoice, subprojects);
			if (invalid != null)
			{
				alreadyInvoiced = true;
				return invalid;
			}

			invoice.CreatedAt = DateTime.UtcNow;
			invoice.CreatedBy = by;
			// Every invoice starts as a draft.
			invoice.Issued = false;
			invoice.IssuedAt = null;
			invoice.IssuedBy = null;
			invoice.Cancelled = false;
			invoice.CancelledAt = null;
			invoice.CancelledBy = null;
			invoice.Paid = false;
			invoice.PaymentDate = null;
			// Written on the Reports page once the invoice exists.
			invoice.WorkCompleted = new List<InvoiceWorkNote>();
			// Asked for once it's saved (RequestInvoiceApproval).
			invoice.Approvals = new List<InvoiceApproval>();
			// Only a PM's Approve links one (ReviewFunctions).
			invoice.ReviewId = null;
			invoice.TimeEntries = TimeEntriesFor(invoice);
			ClearBilledProject(invoice);
			return null;
		}

		public string Validate(Invoice invoice)
		{
			if (invoice == null)
			{
				return "The invoice is missing.";
			}
			if (invoice.Month == default)
			{
				return "Choose the month the invoice is for.";
			}
			if (invoice.Terms < 0)
			{
				return "Payment terms can't be negative.";
			}

			invoice.Lines ??= new List<InvoiceLine>();
			invoice.Taxes ??= new List<InvoiceTax>();
			// Only the parts there are, each once.
			invoice.ExcludedParts = (invoice.ExcludedParts ?? new List<string>())
				.Where(Invoice.PdfParts.Contains)
				.Distinct()
				.ToList();
			return null;
		}

		// An invoice is always dated the last day it bills - its month's, for a
		// whole month. With terms (Net 30) its due date is that many days later;
		// a due date set by hand (no terms) is kept as sent, but can't come
		// before the invoice date.
		public string SetDates(Invoice invoice)
		{
			invoice.InvoiceDate = invoice.To();
			if (invoice.Terms.HasValue)
			{
				invoice.DueDate = invoice.To().AddDays(invoice.Terms.Value);
			}
			if (invoice.DueDate.HasValue && invoice.DueDate < invoice.InvoiceDate)
			{
				return "The due date can't be before the invoice date.";
			}
			return null;
		}

		// The time an invoice bills: its subprojects' entries in its period - on
		// an older invoice, all of its project's.
		public List<UserTimeEntry> TimeEntriesFor(Invoice invoice)
		{
			List<TimeEntry> entries = invoice.ProjectTaskIds != null && invoice.ProjectTaskIds.Count > 0
				? _timeEntryRepo.GetOnTasks(invoice.ProjectTaskIds, invoice.From(), invoice.To())
				: _timeEntryRepo.GetFiltered(null, invoice.ProjectId, invoice.From(), invoice.To(), null, null);
			return entries
				.OrderBy(e => e.Date)
				.Select(UserTimeEntry.From)
				.ToList();
		}

		// A draft has none: its report is built from the project as it is now.
		public void ClearBilledProject(Invoice invoice)
		{
			invoice.BilledAssignments = new List<ProjectAssignment>();
			invoice.BilledRates = new List<ProjectBillingRate>();
			invoice.BilledTasks = new List<ProjectTask>();
			invoice.BilledSubTasks = new List<ProjectSubTask>();
			invoice.BilledExpenses = new List<Expense>();
		}

		// A period other than the whole month, when one was sent: both days, the
		// first no later than the last. Month becomes the month it ends in. A
		// period that's just the whole month is kept as Month alone.
		private static string SetPeriod(Invoice invoice)
		{
			if (invoice.PeriodStart == null && invoice.PeriodEnd == null)
			{
				return null;
			}
			if (invoice.PeriodStart == null || invoice.PeriodEnd == null)
			{
				return "Choose the first and the last day the invoice is for.";
			}
			if (invoice.PeriodStart > invoice.PeriodEnd)
			{
				return "The invoice's first day can't be after its last.";
			}

			invoice.Month = LastDayOf(invoice.PeriodEnd.Value);
			if (invoice.PeriodStart == new DateOnly(invoice.Month.Year, invoice.Month.Month, 1)
				&& invoice.PeriodEnd == invoice.Month)
			{
				invoice.PeriodStart = null;
				invoice.PeriodEnd = null;
			}
			return null;
		}

		// What a new invoice bills: the subprojects chosen - all of ProjectId's
		// when none are - and from them its projects, which must exist and, more
		// than one, all be for the same client. The page's project stays first.
		// Returns why not, or null.
		private string ResolveProjects(Invoice invoice, out List<ProjectTask> subprojects)
		{
			List<string> taskIds = (invoice.ProjectTaskIds ?? new List<string>())
				.Where(id => !string.IsNullOrWhiteSpace(id))
				.Distinct()
				.ToList();
			if (taskIds.Count > 0)
			{
				subprojects = _taskRepo.GetByIds(taskIds);
				if (subprojects.Count != taskIds.Count)
				{
					return "One of those subprojects no longer exists.";
				}
			}
			else if (!string.IsNullOrWhiteSpace(invoice.ProjectId))
			{
				subprojects = _taskRepo.GetByProjects(new[] { invoice.ProjectId });
				taskIds = subprojects.Select(t => t.Id).ToList();
			}
			else
			{
				subprojects = new List<ProjectTask>();
				return "Choose what the invoice is for.";
			}

			List<string> projectIds = (subprojects.Count > 0 ? subprojects.Select(t => t.ProjectId) : new[] { invoice.ProjectId })
				.Where(id => !string.IsNullOrWhiteSpace(id))
				.Distinct()
				.OrderBy(id => id == invoice.ProjectId ? 0 : 1)
				.ToList();
			List<Project> projects = _projectRepo.GetByIds(projectIds);
			if (projectIds.Count == 0 || projects.Count != projectIds.Count)
			{
				return "That project no longer exists.";
			}
			if (projects.Count > 1
				&& (projects.Any(p => string.IsNullOrWhiteSpace(p.CustomerId))
					|| projects.Select(p => p.CustomerId).Distinct().Count() > 1))
			{
				return "The projects on one invoice must all be for the same client.";
			}

			invoice.ProjectTaskIds = taskIds;
			invoice.ProjectIds = projectIds;
			invoice.ProjectId = projectIds[0];
			return null;
		}

		// A subproject is on one invoice for any day. Cancelled ones don't count:
		// cancelling frees their days for a new invoice. Returns why not, or null.
		private string AlreadyInvoiced(Invoice invoice, List<ProjectTask> subprojects)
		{
			Invoice other = _invoiceRepo
				.ActiveCovering(invoice.From(), invoice.To(), invoice.ProjectIds, invoice.ProjectTaskIds, null)
				.FirstOrDefault();
			if (other == null)
			{
				return null;
			}

			// An older invoice bills all of its project.
			bool older = other.ProjectTaskIds == null || other.ProjectTaskIds.Count == 0;
			ProjectTask taken = subprojects.FirstOrDefault(t =>
				older ? t.ProjectId == other.ProjectId : other.ProjectTaskIds.Contains(t.Id));
			return taken == null
				? string.Format("This project already has an invoice for {0}: {1}.", PeriodName(other), other.Number)
				: string.Format("{0} is already on invoice {1} for {2}.", taken.Name, other.Number, PeriodName(other));
		}

		// An invoice's month is kept as its last day, whichever day was sent.
		private static DateOnly LastDayOf(DateOnly date)
		{
			return new DateOnly(date.Year, date.Month, DateTime.DaysInMonth(date.Year, date.Month));
		}

		// "October 2026", or for another period "Feb 1, 2025 – Feb 20, 2025".
		private static string PeriodName(Invoice invoice)
		{
			return invoice.PeriodStart == null
				? invoice.Month.ToString("MMMM yyyy", CultureInfo.InvariantCulture)
				: string.Format(CultureInfo.InvariantCulture, "{0:MMM d, yyyy} – {1:MMM d, yyyy}", invoice.From(), invoice.To());
		}
	}
}
