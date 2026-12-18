using System;

namespace sma.plan
{
	// Every user-facing error the API sends, in one place. Each key must match
	// an entry in the frontend's src/locales/<language>/serverErrors.json (under
	// "serverErrors"); a key the frontend doesn't have yet shows the English
	// Message instead. Same meaning, same key - different meaning, different key,
	// even when the English happens to read the same.
	internal static class Errors
	{
		internal static class Common
		{
			public static readonly ApiError InternalError =
				new("common.internalError", "Internal server error.");

			// A from/to in a list's query string.
			public static readonly ApiError DateInvalid =
				new("common.dateInvalid", "Dates must be written yyyy-MM-dd.");

			public static readonly ApiError DateRangeReversed =
				new("common.dateRangeReversed", "The start date can't be after the end date.");
		}

		// Loading test data (DevSeed).
		internal static class Dev
		{
			public static readonly ApiError SeedOff =
				new("dev.seedOff", "Test data can only be loaded into a database whose name ends in LOADTEST, with ENABLE_DEV_SEED on.");

			public static readonly ApiError SeedOptions =
				new("dev.seedOptions", $"Choose 1 to {DevSeed.MaxPeople} people and 1 to {DevSeed.MaxYears} years.");

			public static readonly ApiError HarvestOff =
				new("dev.harvestOff", "Harvest data can only be imported with ENABLE_DEV_SEED on.");

			public static readonly ApiError HarvestToken =
				new("dev.harvestToken", "Set HARVEST_TOKEN_FILE to the file holding the Harvest token.");
			public static readonly ApiError AccessExport =
				new("dev.accessExport", "ACCESS_EXPORT_FOLDER is set, but there's no tbInvoice, tbClient or tbProject export there.");
		}

		internal static class Auth
		{
			public static readonly ApiError NotSignedIn =
				new("auth.notSignedIn", "Not signed in.");

			public static readonly ApiError AdminRequired =
				new("auth.adminRequired", "Administrator access is required.");

			public static readonly ApiError NotAvailable =
				new("auth.notAvailable", "This action is not available.");
		}

		internal static class TimeEntries
		{
			public static readonly ApiError NotAssigned =
				new("timeEntries.notAssigned", "You are not assigned to that sub-task.");

			public static readonly ApiError NotYours =
				new("timeEntries.notYours", "That entry belongs to another team member.");

			public static readonly ApiError FilterRequired =
				new("timeEntries.filterRequired", "Choose a person, a project or dates to list time entries.");

			public static readonly ApiError NotFound =
				new("timeEntries.notFound", "That time entry no longer exists.");

			public static readonly ApiError LockRange =
				new("timeEntries.lockRange", "Choose the days to lock or unlock, written yyyy-MM-dd.");

			public static readonly ApiError LockTooLong =
				new("timeEntries.lockTooLong", $"Lock or unlock at most {TimeEntryFunctions.MaxLockMonths} months at a time.", new { months = TimeEntryFunctions.MaxLockMonths });
		}

		internal static class Reviews
		{
			public static readonly ApiError MonthInvalid =
				new("reviews.monthInvalid", "Choose the month, written yyyy-MM.");

			public static readonly ApiError MonthNotStarted =
				new("reviews.monthNotStarted", "That month hasn't started yet.");

			public static readonly ApiError ProjectNotFound =
				new("reviews.projectNotFound", "That project no longer exists.");

			public static readonly ApiError ProjectNotBillable =
				new("reviews.projectNotBillable", "That project isn't billable, so it has nothing to review.");

			public static readonly ApiError ProjectNoManager =
				new("reviews.projectNoManager", "That project has no project manager. Set one on the project first.");

			public static readonly ApiError ProjectNoHours =
				new("reviews.projectNoHours", "That project has no hours that month.");

			public static readonly ApiError NotFound =
				new("reviews.notFound", "That review no longer exists.");

			public static readonly ApiError NotYours =
				new("reviews.notYours", "That review is another project manager's.");

			public static readonly ApiError NotPending =
				new("reviews.notPending", "That review has been approved, so it can't be regenerated.");

			public static readonly ApiError AlreadyApproved =
				new("reviews.alreadyApproved", "That review has already been approved.");

			public static readonly ApiError Changed =
				new("reviews.changed", "The timesheets changed since this review was added up. Regenerate it, check it, then approve.");

			public static readonly ApiError TooManyChanges =
				new("reviews.tooManyChanges", "Save at most 5000 changes at a time.");

			public static readonly ApiError NotSendable =
				new("reviews.notSendable", "Only an approved review whose invoice is a draft or cancelled can be sent back.");

			public static readonly ApiError InvoiceIssued =
				new("reviews.invoiceIssued", "Its invoice has been issued. Cancel the invoice first, then send it back.");

			public static readonly ApiError NoteTooLong =
				new("reviews.noteTooLong", "Keep the note to 1000 characters.");

			public static readonly ApiError WorkCompletedTooLong =
				new("reviews.workCompletedTooLong", "Keep the work completed to 4000 characters.");

			public static readonly ApiError NoteRequired =
				new("reviews.noteRequired", "Say why you're un-approving it, for the accountant.");

			public static readonly ApiError NotUnapprovable =
				new("reviews.notUnapprovable", "Only an approved review whose invoice is still a draft can be un-approved.");

			public static readonly ApiError AlreadyUnapproved =
				new("reviews.alreadyUnapproved", "You've already un-approved it. The accountant will send it back to you.");

			public static readonly ApiError ApprovalNoteRequired =
				new("reviews.approvalNoteRequired", "You changed what's billable, so say why, for the accountant.");

			public static readonly ApiError NotUnapproved =
				new("reviews.notUnapproved", "That review hasn't been un-approved.");
		}

		internal static class Projects
		{
			public static readonly ApiError PaidTimeOffNotDeletable =
				new("projects.paidTimeOffNotDeletable", "The paid hours off project can't be deleted: everyone's leave and holidays are logged to it.");
		}

		// PDF layouts from the pdfme Designer (PdfTemplateFunctions).
		internal static class PdfTemplates
		{
			public static readonly ApiError NameRequired =
				new("pdfTemplates.nameRequired", "A template name is required.");

			public static readonly ApiError NameTooLong =
				new("pdfTemplates.nameTooLong", $"A template name can be at most {PdfTemplate.MaxNameLength} characters.",
					new { max = PdfTemplate.MaxNameLength });

			public static ApiError NameTaken(string name) =>
				new("pdfTemplates.nameTaken", $"There's already a template called {name}.", new { name });

			public static readonly ApiError TypeInvalid =
				new("pdfTemplates.typeInvalid", "That isn't a kind of template the app has.");

			public static readonly ApiError TemplateInvalid =
				new("pdfTemplates.templateInvalid", "The template is missing or isn't a pdfme template.");

			public static readonly ApiError NotFound =
				new("pdfTemplates.notFound", "That template no longer exists.");
		}

		// Invoice packages: a project's invoice PDF sections (InvoicePackageFunctions).
		internal static class InvoicePackages
		{
			public static readonly ApiError NameRequired =
				new("invoicePackages.nameRequired", "A package name is required.");

			public static readonly ApiError NameTooLong =
				new("invoicePackages.nameTooLong", $"A package name can be at most {InvoicePackage.MaxNameLength} characters.",
					new { max = InvoicePackage.MaxNameLength });

			public static ApiError NameTaken(string name) =>
				new("invoicePackages.nameTaken", $"There's already a package called {name}.", new { name });

			public static readonly ApiError SectionsInvalid =
				new("invoicePackages.sectionsInvalid", "The package's sections aren't valid: each kind at most once, with the $ info section included.");

			public static readonly ApiError TemplateNotFound =
				new("invoicePackages.templateNotFound", "A template the package uses no longer exists. Choose another, or Default.");

			public static readonly ApiError NotFound =
				new("invoicePackages.notFound", "That package no longer exists.");
		}

		internal static class Holidays
		{
			public static readonly ApiError DateRequired =
				new("holidays.dateRequired", "A date is required.");

			public static readonly ApiError NameRequired =
				new("holidays.nameRequired", "A holiday name is required.");

			// The date goes to the frontend as "2026-12-25".
			public static ApiError DateTaken(DateOnly date) =>
				new("holidays.dateTaken",
					$"There's already a holiday on {date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}.",
					new { date = date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) });

			public static readonly ApiError NotFound =
				new("holidays.notFound", "That holiday no longer exists.");
		}

		internal static class TeamMembers
		{
			public static readonly ApiError CapacityInvalid =
				new("teamMembers.capacityInvalid", $"Capacity is hours a week: from 0 to {TeamMember.MaxWeeklyCapacity}.", new { max = TeamMember.MaxWeeklyCapacity });

			public static readonly ApiError NotFound =
				new("teamMembers.notFound", "That team member no longer exists.");

			public static readonly ApiError NoLogin =
				new("teamMembers.noLogin", "This person has never signed in, so they have no permissions to change.");

			public static readonly ApiError OwnAdmin =
				new("teamMembers.ownAdmin", "You can't take away your own administrator access. Ask another admin.");

			public static readonly ApiError PermissionsInvalid =
				new("teamMembers.permissionsInvalid", "Send admin and projectManager, each true or false.");
		}

		internal static class StaffHours
		{
			public static readonly ApiError RangeRequired =
				new("staffHours.rangeRequired", "Choose the days to add up: from and to.");

			public static readonly ApiError RangeTooLong =
				new("staffHours.rangeTooLong", $"Choose at most {StaffHoursFunctions.MaxDays} days.", new { days = StaffHoursFunctions.MaxDays });
		}

		internal static class Expenses
		{
			public static readonly ApiError SignInRequired =
				new("expenses.signInRequired", "Sign in to see and submit expenses.");

			// An admin listing everyone's expenses must narrow it down.
			public static readonly ApiError FilterRequired =
				new("expenses.filterRequired", "Choose a project or dates to list expenses.");

			public static readonly ApiError BadStatus =
				new("expenses.badStatus", "Choose Submitted, Approved or Rejected.");

			public static readonly ApiError NotYourProject =
				new("expenses.notYourProject", "That project isn't one you manage.");

			public static readonly ApiError SendAsFormWithReceipt =
				new("expenses.sendAsFormWithReceipt", "Send the expense as a form with its receipt attached.");

			public static readonly ApiError SendAsForm =
				new("expenses.sendAsForm", "Send the expense as a form.");

			public static readonly ApiError NotOnProject =
				new("expenses.notOnProject", "You are not assigned to that project.");

			public static readonly ApiError PersonNotFound =
				new("expenses.personNotFound", "That team member no longer exists.");

			public static readonly ApiError NotFound =
				new("expenses.notFound", "That expense no longer exists.");

			public static readonly ApiError NotYours =
				new("expenses.notYours", "That expense belongs to someone else.");

			public static readonly ApiError LockedForChange =
				new("expenses.lockedForChange", "This expense is approved and locked. Send it back to review to change it.");

			public static readonly ApiError LockedForDelete =
				new("expenses.lockedForDelete", "This expense is approved and locked. Send it back to review to delete it.");

			public static readonly ApiError AdminCantReplaceReceipt =
				new("expenses.adminCantReplaceReceipt", "Admins can't replace receipts.");

			public static readonly ApiError CantReviewOwn =
				new("expenses.cantReviewOwn", "Another admin must review your own expenses.");

			public static readonly ApiError AlreadyReimbursed =
				new("expenses.alreadyReimbursed", "This expense has been reimbursed and can't be reviewed again.");

			// The month goes to the frontend as "2026-09", so each language can
			// write it its own way; the English text spells it out.
			public static ApiError BilledOnInvoice(int number, DateOnly month) =>
				new("expenses.billedOnInvoice",
					$"This expense was billed on invoice {number} ({month.ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture)}), so it can't be changed. To change it, cancel the invoice first.",
					new { number, month = month.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture) });

			public static readonly ApiError ChooseReviewAction =
				new("expenses.chooseReviewAction", "Choose approve, reject or back to review.");

			public static readonly ApiError RejectionReasonRequired =
				new("expenses.rejectionReasonRequired", "Give a reason for rejecting the expense.");

			public static readonly ApiError ReceiptNotFound =
				new("expenses.receiptNotFound", "That receipt no longer exists.");

			public static readonly ApiError ReceiptRequired =
				new("expenses.receiptRequired", "Attach a receipt or invoice for the expense.");

			public static readonly ApiError ReceiptTooLarge =
				new("expenses.receiptTooLarge", "The receipt is too large - it must be under 10 MB.");

			public static readonly ApiError ReceiptType =
				new("expenses.receiptType", "The receipt must be a photo or a PDF.");

			public static readonly ApiError DateRequired =
				new("expenses.dateRequired", "A date is required.");

			public static readonly ApiError DateInFuture =
				new("expenses.dateInFuture", "The date can't be in the future.");

			public static readonly ApiError ProjectRequired =
				new("expenses.projectRequired", "Select a project.");

			public static readonly ApiError SubprojectNotInProject =
				new("expenses.subprojectNotInProject", "That subproject doesn't belong to the selected project.");

			public static readonly ApiError CategoryInvalid =
				new("expenses.categoryInvalid", "Select a valid type of expense.");

			public static readonly ApiError MealNotesRequired =
				new("expenses.mealNotesRequired", "Notes are required for meals: say who it was with and why.");

			public static readonly ApiError AmountRequired =
				new("expenses.amountRequired", "Enter an amount above 0.");

			public static readonly ApiError AmountCents =
				new("expenses.amountCents", "Use dollars and cents, e.g. 19.99.");
		}
	}
}
