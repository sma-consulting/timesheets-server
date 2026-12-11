using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace sma.plan
{
	// Invoices, made and changed by admins. A project manager may look at the
	// issued ones billing a project they manage, but not change them. The page
	// sends the invoice as edited; the server alone sets its number, who
	// created it and when, its status, and the time entries it bills, whatever
	// the request says.
	internal class InvoiceFunctions : RequestHandler
	{
		private readonly IInvoiceRepo _invoiceRepo;
		private readonly IProjectRepo _projectRepo;
		private readonly ITimeEntryRepo _timeEntryRepo;
		private readonly IExpenseRepo _expenseRepo;
		private readonly IProjectAssignmentRepo _assignmentRepo;
		private readonly IProjectBillingRateRepo _rateRepo;
		private readonly IProjectTaskRepo _taskRepo;
		private readonly IProjectSubTaskRepo _subTaskRepo;
		private readonly IProjectService _projectService;
		private readonly ISecurityService _securityService;
		private readonly IInvoiceDraftService _drafts;
		private readonly IPendingReviewRepo _pendingReviewRepo;
		private readonly ITimeEntryService _timeEntryService;

		public InvoiceFunctions(
			IInvoiceRepo invoiceRepo,
			IProjectRepo projectRepo,
			ITimeEntryRepo timeEntryRepo,
			IExpenseRepo expenseRepo,
			IProjectAssignmentRepo assignmentRepo,
			IProjectBillingRateRepo rateRepo,
			IProjectTaskRepo taskRepo,
			IProjectSubTaskRepo subTaskRepo,
			IProjectService projectService,
			ISecurityService securityService,
			IInvoiceDraftService drafts,
			IPendingReviewRepo pendingReviewRepo,
			ITimeEntryService timeEntryService)
		{
			_drafts = drafts;
			_pendingReviewRepo = pendingReviewRepo;
			_timeEntryService = timeEntryService;
			_invoiceRepo = invoiceRepo;
			_projectRepo = projectRepo;
			_timeEntryRepo = timeEntryRepo;
			_expenseRepo = expenseRepo;
			_assignmentRepo = assignmentRepo;
			_rateRepo = rateRepo;
			_taskRepo = taskRepo;
			_subTaskRepo = subTaskRepo;
			_projectService = projectService;
			_securityService = securityService;
		}

		[Allow(Role.Admin)]
		[Function("CreateInvoice")]
		public async Task<IActionResult> RunCreateInvoice(
			[HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "invoice/")] HttpRequest req)
		{
			Invoice invoice = JsonConvert.DeserializeObject<Invoice>(
				await new StreamReader(req.Body).ReadToEndAsync());

			string invalid = _drafts.PrepareNew(invoice, _securityService.GetCurrentUserId(), out _);
			if (invalid != null)
			{
				return Invalid(invalid);
			}

			return Ok(
				() => _invoiceRepo.CreateNumbered(invoice),
				(i) => new
				{
					invoice = i
				});
		}


		// Any invoice for an admin; for a project manager, an issued one billing
		// a project they manage - the whole invoice, as the client got it - or a
		// draft they've been asked to approve.
		[Allow(Role.SignedIn)]
		[Function("GetInvoice")]
		public async Task<IActionResult> RunGetInvoice(
			[HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "invoice/{id}/")] HttpRequest req, string id)
		{
			if (_securityService.IsCurrentUserAdmin())
			{
				return Ok(
					() => _invoiceRepo.Get(id),
					(i) => new
					{
						invoice = i
					});
			}

			Invoice stored = _invoiceRepo.Find(id);
			HashSet<string> managed = _projectService.ManagedProjectIds();
			if (stored == null || !(stored.Issued || AskedOf(stored) != null) || !stored.AllProjectIds().Any(managed.Contains))
			{
				return Forbidden("That invoice isn't on a project you manage.");
			}

			return Ok(
				() => WithBilledCopies(new List<Invoice> { stored })[0],
				(i) => new
				{
					invoice = i
				});
		}


		// Invoices for lists, as summaries: everything but the copies kept for
		// their reports, which come with the invoice itself (GetInvoice).
		// Narrowed by ?projectId=, ?issued=true, and ?from=&to= (yyyy-MM-dd) on
		// the month billed - with ?includeOpen=true adding every invoice still
		// open (not paid, not cancelled) whatever its month, so a range never
		// hides what's still owed. Any invoice for an admin. A project manager
		// gets the issued ones - sent, paid or cancelled - on the projects they
		// manage, and the drafts they've been asked to approve; anyone else, none.
		[Allow(Role.SignedIn)]
		[Function("GetAllInvoice")]
		public async Task<IActionResult> RunGetAllInvoice(
			[HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "invoice/")] HttpRequest req)
		{
			ApiError badDates = ReadDateRange(req, out DateOnly? from, out DateOnly? to);
			if (badDates != null)
			{
				return Invalid(badDates);
			}
			string projectId = QueryValue(req, "projectId");
			bool issuedOnly = string.Equals(QueryValue(req, "issued"), "true", StringComparison.OrdinalIgnoreCase);
			bool includeOpen = string.Equals(QueryValue(req, "includeOpen"), "true", StringComparison.OrdinalIgnoreCase);

			if (_securityService.IsCurrentUserAdmin())
			{
				return Ok(
					() => _invoiceRepo.GetSummaries(projectId == null ? null : new[] { projectId }, issuedOnly, from, to, includeOpen),
					(i) => new
					{
						invoiceList = i
					});
			}

			HashSet<string> managed = _projectService.ManagedProjectIds();
			IEnumerable<string> theirs = projectId == null ? managed : managed.Where(id => id == projectId);
			return Ok(
				() => _invoiceRepo.GetSummaries(theirs, issuedOnly: true, from, to, includeOpen,
					approverId: _securityService.GetCurrentTeamMemberId()),
				(i) => new
				{
					invoiceList = i
				});
		}


		// Saves changes to a draft. What it bills and its month, and everything
		// the server sets, stay as they were.
		[Allow(Role.Admin)]
		[Function("UpdateInvoice")]
		public async Task<IActionResult> RunUpdateInvoice(
			[HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "invoice/{id}/update/")] HttpRequest req, string id)
		{
			Invoice invoice = JsonConvert.DeserializeObject<Invoice>(
				await new StreamReader(req.Body).ReadToEndAsync());

			Invoice stored = _invoiceRepo.Find(id);
			if (stored == null)
			{
				return Invalid("That invoice no longer exists.");
			}
			if (stored.Issued || stored.Cancelled)
			{
				return Invalid("An issued or cancelled invoice can't be changed.");
			}

			if (invoice == null)
			{
				return Invalid("The invoice is missing.");
			}
			invoice.Id = id;
			invoice.ProjectId = stored.ProjectId;
			invoice.ProjectIds = stored.ProjectIds ?? new List<string>();
			invoice.ProjectTaskIds = stored.ProjectTaskIds ?? new List<string>();
			invoice.Month = stored.Month;
			invoice.PeriodStart = stored.PeriodStart;
			invoice.PeriodEnd = stored.PeriodEnd;

			string invalid = _drafts.Validate(invoice) ?? _drafts.SetDates(invoice);
			if (invalid != null)
			{
				return Invalid(invalid);
			}

			invoice.Number = stored.Number;
			invoice.ReviewId = stored.ReviewId;
			invoice.CreatedAt = stored.CreatedAt;
			invoice.CreatedBy = stored.CreatedBy;
			invoice.Issued = stored.Issued;
			invoice.IssuedAt = stored.IssuedAt;
			invoice.IssuedBy = stored.IssuedBy;
			invoice.Cancelled = stored.Cancelled;
			invoice.CancelledAt = stored.CancelledAt;
			invoice.CancelledBy = stored.CancelledBy;
			invoice.Paid = stored.Paid;
			invoice.PaymentDate = stored.PaymentDate;
			// Written on the Reports page, not the invoice's own editor.
			invoice.WorkCompleted = stored.WorkCompleted ?? new List<InvoiceWorkNote>();
			// A draft a PM's review made keeps their approval: they approved the
			// month's hours, which an admin tidying the invoice doesn't change -
			// Send back to PM is for when they should look again. On any other,
			// the project managers asked stay asked, but what they said was about
			// the invoice as it was: each waits for them to look again.
			invoice.Approvals = !string.IsNullOrEmpty(stored.ReviewId)
				? stored.Approvals ?? new List<InvoiceApproval>()
				: (stored.Approvals ?? new List<InvoiceApproval>())
					.Select(a =>
					{
						a.Status = InvoiceApproval.StatusRequested;
						a.Comment = null;
						a.DecidedAt = null;
						return a;
					})
					.ToList();
			// A draft bills its period's hours as they are now - except one a PM's
			// review made, which bills the hours they approved, as copied then.
			invoice.TimeEntries = !string.IsNullOrEmpty(stored.ReviewId)
				? stored.TimeEntries ?? new List<UserTimeEntry>()
				: _drafts.TimeEntriesFor(invoice);
			_drafts.ClearBilledProject(invoice);

			return Ok(
				() => _invoiceRepo.Update(invoice).Item2,
				(i) => new
				{
					invoice = i
				});
		}


		// Only a draft can go. An issued invoice was sent to the customer, so it
		// stays on record (cancelled, if need be) with its number. A draft a
		// PM's review made goes back to them as it goes, as Send back to PM does
		// (ReviewFunctions) but with no note: their review waits for them again
		// and its month unlocks - else the month would be stuck approved, with
		// no draft to send back from.
		[Allow(Role.Admin)]
		[Function("DeleteInvoice")]
		public async Task<IActionResult> RunDeleteInvoice(
			[HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = "invoice/{id}/")] HttpRequest req, string id)
		{
			Invoice stored = _invoiceRepo.Find(id);
			if (stored == null)
			{
				return Invalid("That invoice no longer exists.");
			}
			if (stored.Issued || stored.Cancelled)
			{
				return Invalid("An issued or cancelled invoice stays on record and can't be deleted.");
			}

			return Ok(
				() =>
				{
					PendingReview review = string.IsNullOrEmpty(stored.ReviewId) ? null : _pendingReviewRepo.Find(stored.ReviewId);
					string me = _securityService.GetCurrentTeamMemberId();
					DateTime now = DateTime.UtcNow;
					if (review != null
						&& _pendingReviewRepo.SendBack(review.Id, stored.Id, me, now, null,
							new ReviewEvent { Kind = ReviewEvent.KindDraftDeleted, By = me, At = now }))
					{
						(DateOnly from, DateOnly to) = ReviewMath.MonthDays(review.Month);
						_timeEntryService.Lock(null, review.ProjectId, from, to, false);
					}
					return _invoiceRepo.Delete(id);
				},
				(i) => new
				{
					deletedInvoice = i
				});
		}


		// Sends a saved draft to the customer. From then on it's locked, the hours
		// it bills are frozen as they are now, and its expenses are marked
		// invoiced so no later invoice bills them again.
		[Allow(Role.Admin)]
		[Function("IssueInvoice")]
		public async Task<IActionResult> RunIssueInvoice(
			[HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "invoice/{id}/issue/")] HttpRequest req, string id)
		{
			Invoice stored = _invoiceRepo.Find(id);
			if (stored == null)
			{
				return Invalid("That invoice no longer exists.");
			}
			if (stored.Cancelled)
			{
				return Invalid("A cancelled invoice can't be issued.");
			}
			if (stored.Issued)
			{
				return Invalid("That invoice has already been issued.");
			}
			// A draft a PM's review made, which the PM has since un-approved:
			// held until it's sent back to them and approved again.
			if (!string.IsNullOrEmpty(stored.ReviewId)
				&& (stored.Approvals ?? new List<InvoiceApproval>()).Any(a => a.Status != InvoiceApproval.StatusApproved))
			{
				return Invalid("Its project manager has un-approved this month. Send it back to them, and issue it once they've approved it again.");
			}

			stored.Issued = true;
			stored.IssuedAt = DateTime.UtcNow;
			stored.IssuedBy = _securityService.GetCurrentUserId();
			// The hours as they are now - or, on a draft a PM's review made, the
			// ones they approved, copied when they did.
			if (string.IsNullOrEmpty(stored.ReviewId))
			{
				stored.TimeEntries = _drafts.TimeEntriesFor(stored);
			}
			stored.TimeEntries ??= new List<UserTimeEntry>();
			CopyBilledProject(stored);
			CopyBilledExpenses(stored, _expenseRepo.GetByIds(ExpenseIdsOf(stored)));

			return Ok(
				() =>
				{
					Invoice issued = _invoiceRepo.Update(stored).Item2;
					MarkExpensesInvoiced(issued, true);
					_timeEntryRepo.MarkInvoiced(
						(issued.TimeEntries ?? new List<UserTimeEntry>()).Select(e => e.TimeEntryId),
						issued.Id);
					return issued;
				},
				(i) => new
				{
					invoice = i
				});
		}


		// Withdraws an issued invoice. It stays on record with its number; its
		// expenses are free to bill again, and its month is free for a new
		// invoice. A paid invoice has to be marked unpaid first.
		[Allow(Role.Admin)]
		[Function("CancelInvoice")]
		public async Task<IActionResult> RunCancelInvoice(
			[HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "invoice/{id}/cancel/")] HttpRequest req, string id)
		{
			Invoice stored = _invoiceRepo.Find(id);
			if (stored == null)
			{
				return Invalid("That invoice no longer exists.");
			}
			if (!stored.Issued)
			{
				return Invalid("Only an issued invoice can be cancelled. A draft can simply be deleted.");
			}
			if (stored.Cancelled)
			{
				return Invalid("That invoice is already cancelled.");
			}
			if (stored.Paid)
			{
				return Invalid("A paid invoice can't be cancelled. Mark it unpaid first.");
			}

			stored.Cancelled = true;
			stored.CancelledAt = DateTime.UtcNow;
			stored.CancelledBy = _securityService.GetCurrentUserId();

			return Ok(
				() =>
				{
					Invoice cancelled = _invoiceRepo.Update(stored).Item2;
					MarkExpensesInvoiced(cancelled, false);
					_timeEntryRepo.ClearInvoiced(cancelled.Id);
					return cancelled;
				},
				(i) => new
				{
					invoice = i
				});
		}


		// Records the customer's payment on an issued invoice, or takes it back.
		[Allow(Role.Admin)]
		[Function("SetInvoicePayment")]
		public async Task<IActionResult> RunSetInvoicePayment(
			[HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "invoice/{id}/payment/")] HttpRequest req, string id)
		{
			PaymentRequest payment = JsonConvert.DeserializeObject<PaymentRequest>(
				await new StreamReader(req.Body).ReadToEndAsync());
			if (payment == null)
			{
				return Invalid("The payment is missing.");
			}

			Invoice stored = _invoiceRepo.Find(id);
			if (stored == null)
			{
				return Invalid("That invoice no longer exists.");
			}
			if (!stored.Issued || stored.Cancelled)
			{
				return Invalid("A payment can only be recorded on an issued invoice.");
			}
			if (payment.Paid && !payment.PaymentDate.HasValue)
			{
				return Invalid("Enter the date the payment was received.");
			}
			if (payment.Paid && payment.PaymentDate > DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1))
			{
				return Invalid("The payment date can't be in the future.");
			}

			stored.Paid = payment.Paid;
			stored.PaymentDate = payment.Paid ? payment.PaymentDate : null;

			return Ok(
				() => _invoiceRepo.Update(stored).Item2,
				(i) => new
				{
					invoice = i
				});
		}


		private class PaymentRequest
		{
			public bool Paid { get; set; }

			public DateOnly? PaymentDate { get; set; }
		}


		// One project's "work completed this period" for its progress report:
		// { "projectId": ..., "text": ... }. On a draft or an issued invoice -
		// the report is often finished after issuing - but not a cancelled one.
		// Only the notes are read and written.
		[Allow(Role.Admin)]
		[Function("SaveInvoiceWorkCompleted")]
		public async Task<IActionResult> RunSaveInvoiceWorkCompleted(
			[HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "invoice/{id}/workCompleted/")] HttpRequest req, string id)
		{
			InvoiceWorkNote note = JsonConvert.DeserializeObject<InvoiceWorkNote>(
				await new StreamReader(req.Body).ReadToEndAsync());
			if (note == null || string.IsNullOrWhiteSpace(note.ProjectId))
			{
				return Invalid("Say which project the work is for.");
			}
			string text = (note.Text ?? "").Trim();
			if (text.Length > MaxWorkCompletedLength)
			{
				return Invalid(string.Format("Keep the work completed under {0} characters.", MaxWorkCompletedLength));
			}

			Invoice stored = _invoiceRepo.FindWorkCompleted(id);
			if (stored == null)
			{
				return Invalid("That invoice no longer exists.");
			}
			if (stored.Cancelled)
			{
				return Invalid("A cancelled invoice can't be changed.");
			}
			if (!stored.AllProjectIds().Contains(note.ProjectId))
			{
				return Invalid("That project isn't on this invoice.");
			}

			List<InvoiceWorkNote> notes = (stored.WorkCompleted ?? new List<InvoiceWorkNote>())
				.Where(n => n.ProjectId != note.ProjectId)
				.ToList();
			if (text.Length > 0)
			{
				notes.Add(new InvoiceWorkNote { ProjectId = note.ProjectId, Text = text });
			}

			return Ok(
				() =>
				{
					_invoiceRepo.SetWorkCompleted(id, notes);
					return notes;
				},
				(n) => new
				{
					workCompleted = n
				});
		}

		private const int MaxWorkCompletedLength = 4000;


		// Asks the project managers of a draft's projects to approve it: one
		// approval each, with the projects of theirs it bills. Asking again
		// starts them all over - after the draft's changed as they asked, say.
		[Allow(Role.Admin)]
		[Function("RequestInvoiceApproval")]
		public async Task<IActionResult> RunRequestInvoiceApproval(
			[HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "invoice/{id}/requestApproval/")] HttpRequest req, string id)
		{
			Invoice stored = _invoiceRepo.Find(id);
			if (stored == null)
			{
				return Invalid("That invoice no longer exists.");
			}
			if (stored.Issued || stored.Cancelled)
			{
				return Invalid("Only a draft is approved by its project managers.");
			}

			List<Project> projects = _projectRepo.GetByIds(stored.AllProjectIds());
			List<InvoiceApproval> approvals = projects
				.Where(p => !string.IsNullOrEmpty(p.ProjectManagerId))
				.GroupBy(p => p.ProjectManagerId)
				.Select(g => new InvoiceApproval
				{
					ProjectManagerId = g.Key,
					ProjectIds = g.Select(p => p.Id).ToList(),
					Status = InvoiceApproval.StatusRequested,
					RequestedAt = DateTime.UtcNow,
					RequestedBy = _securityService.GetCurrentUserId(),
				})
				.ToList();
			if (approvals.Count == 0)
			{
				return Invalid("None of this invoice's projects has a project manager to approve it.");
			}

			return Ok(
				() =>
				{
					_invoiceRepo.SetApprovals(id, approvals);
					return approvals;
				},
				(a) => new
				{
					approvals = a
				});
		}


		// A project manager's say on a draft they were asked to approve:
		// { "approved": true } or { "approved": false, "comment": "what to
		// change" }. Only their own approval changes.
		[Allow(Role.SignedIn)]
		[Function("DecideInvoiceApproval")]
		public async Task<IActionResult> RunDecideInvoiceApproval(
			[HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "invoice/{id}/approval/")] HttpRequest req, string id)
		{
			ApprovalDecision decision = JsonConvert.DeserializeObject<ApprovalDecision>(
				await new StreamReader(req.Body).ReadToEndAsync());
			if (decision == null)
			{
				return Invalid("Say whether you approve it.");
			}
			string comment = (decision.Comment ?? "").Trim();
			if (!decision.Approved && comment.Length == 0)
			{
				return Invalid("Say what needs changing.");
			}
			if (comment.Length > MaxWorkCompletedLength)
			{
				return Invalid(string.Format("Keep the comment under {0} characters.", MaxWorkCompletedLength));
			}

			Invoice stored = _invoiceRepo.Find(id);
			if (stored == null)
			{
				return Invalid("That invoice no longer exists.");
			}
			InvoiceApproval mine = AskedOf(stored);
			if (mine == null)
			{
				return Forbidden("You haven't been asked to approve that invoice.");
			}
			if (stored.Issued || stored.Cancelled)
			{
				return Invalid("That invoice has already been issued or cancelled.");
			}

			mine.Status = decision.Approved ? InvoiceApproval.StatusApproved : InvoiceApproval.StatusChangesRequested;
			mine.Comment = decision.Approved ? null : comment;
			mine.DecidedAt = DateTime.UtcNow;

			return Ok(
				() =>
				{
					_invoiceRepo.SetApprovals(id, stored.Approvals);
					return stored.Approvals;
				},
				(a) => new
				{
					approvals = a
				});
		}

		private class ApprovalDecision
		{
			public bool Approved { get; set; }

			public string Comment { get; set; }
		}


		// How many drafts wait for the signed-in project manager to approve
		// them, for the Invoices menu item.
		[Allow(Role.SignedIn)]
		[Function("CountInvoicesAwaitingMyApproval")]
		public async Task<IActionResult> RunCountInvoicesAwaitingMyApproval(
			[HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "invoice/awaitingMyApproval/")] HttpRequest req)
		{
			return Ok(
				() => _invoiceRepo.CountAwaitingApproval(_securityService.GetCurrentTeamMemberId()),
				(n) => new
				{
					count = n
				});
		}

		// The signed-in person's approval on the invoice, or null if they
		// weren't asked.
		private InvoiceApproval AskedOf(Invoice invoice)
		{
			string me = _securityService.GetCurrentTeamMemberId();
			return string.IsNullOrEmpty(me)
				? null
				: (invoice.Approvals ?? new List<InvoiceApproval>()).FirstOrDefault(a => a.ProjectManagerId == me);
		}

		// The ids of the expenses an invoice bills.
		private static HashSet<string> ExpenseIdsOf(Invoice invoice)
		{
			return (invoice.Lines ?? new List<InvoiceLine>())
				.Select(l => l.ExpenseId)
				.Where(e => !string.IsNullOrWhiteSpace(e))
				.ToHashSet();
		}

		// Marks the expenses an invoice bills as invoiced (when it's issued) or
		// frees them again (when it's cancelled). Ones deleted since are skipped.
		private void MarkExpensesInvoiced(Invoice invoice, bool invoiced)
		{
			HashSet<string> ids = ExpenseIdsOf(invoice);
			if (ids.Count == 0)
			{
				return;
			}

			foreach (Expense expense in _expenseRepo.GetByIds(ids))
			{
				if (expense.Invoiced != invoiced)
				{
					expense.Invoiced = invoiced;
					_expenseRepo.Update(expense);
				}
			}
		}

		// Copies what priced and grouped the invoice's hours, as it is at issue:
		// its projects' assignments, billing rates (each project's rate list's,
		// tagged with the project), tasks and sub-tasks.
		private void CopyBilledProject(Invoice invoice)
		{
			List<string> projectIds = invoice.AllProjectIds();
			invoice.BilledAssignments = _assignmentRepo.GetByProjects(projectIds);
			invoice.BilledRates = _rateRepo.GetForProjects(_projectRepo.GetByIds(projectIds));
			invoice.BilledTasks = _taskRepo.GetByProjects(projectIds);

			// A sub-task's ProjectId is missing on older records, so its task
			// decides too.
			HashSet<string> taskIds = invoice.BilledTasks.Select(t => t.Id).ToHashSet();
			invoice.BilledSubTasks = _subTaskRepo.GetInProjects(projectIds, taskIds);
		}

		// Copies the expenses the invoice bills, as they are at issue.
		private static void CopyBilledExpenses(Invoice invoice, IEnumerable<Expense> expenses)
		{
			HashSet<string> ids = ExpenseIdsOf(invoice);
			invoice.BilledExpenses = ids.Count == 0
				? new List<Expense>()
				: expenses.Where(e => ids.Contains(e.Id)).ToList();
		}

		// For a project manager, who can't read a project's rates or other
		// people's expenses: invoices issued before the copies were kept get the
		// missing ones from the project as it is now - what an admin's page
		// falls back on too. Only on the way out; nothing is saved.
		private List<Invoice> WithBilledCopies(List<Invoice> invoices)
		{
			List<Expense> expenses = null;
			foreach (Invoice invoice in invoices)
			{
				if ((invoice.BilledAssignments?.Count ?? 0) == 0 && (invoice.BilledRates?.Count ?? 0) == 0)
				{
					CopyBilledProject(invoice);
				}
				if ((invoice.BilledExpenses?.Count ?? 0) == 0 && ExpenseIdsOf(invoice).Count > 0)
				{
					// Just the expenses these invoices bill, in one read.
					expenses ??= _expenseRepo.GetByIds(invoices.SelectMany(i => ExpenseIdsOf(i)));
					CopyBilledExpenses(invoice, expenses);
				}
			}
			return invoices;
		}
	}
}
