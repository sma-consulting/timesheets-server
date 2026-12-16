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
	// The month's review. The accounting admin checks everyone's hours on Staff
	// hours, then completes the review: each billable project with hours that
	// month gets a PendingReview, for its PM to review and approve (which
	// makes it a draft invoice). It can be completed for one project first, to
	// try it, and for the rest later: a project that already has its review
	// for the month isn't sent again.
	internal class ReviewFunctions : RequestHandler
	{
		private readonly ITimeEntryRepo _timeEntryRepo;
		private readonly ITimeEntryService _timeEntryService;
		private readonly IProjectRepo _projectRepo;
		private readonly IExpenseRepo _expenseRepo;
		private readonly IPricingService _pricingService;
		private readonly IMonthReviewRepo _monthReviewRepo;
		private readonly IPendingReviewRepo _pendingReviewRepo;
		private readonly ISecurityService _securityService;
		private readonly IInvoiceRepo _invoiceRepo;
		private readonly IInvoiceDraftService _invoiceDrafts;

		public ReviewFunctions(
			ITimeEntryRepo timeEntryRepo,
			ITimeEntryService timeEntryService,
			IProjectRepo projectRepo,
			IExpenseRepo expenseRepo,
			IPricingService pricingService,
			IMonthReviewRepo monthReviewRepo,
			IPendingReviewRepo pendingReviewRepo,
			ISecurityService securityService,
			IInvoiceRepo invoiceRepo,
			IInvoiceDraftService invoiceDrafts)
		{
			_invoiceRepo = invoiceRepo;
			_invoiceDrafts = invoiceDrafts;
			_timeEntryRepo = timeEntryRepo;
			_timeEntryService = timeEntryService;
			_projectRepo = projectRepo;
			_expenseRepo = expenseRepo;
			_pricingService = pricingService;
			_monthReviewRepo = monthReviewRepo;
			_pendingReviewRepo = pendingReviewRepo;
			_securityService = securityService;
		}

		// { month: "2026-11", projectId: null for every project, or one }.
		// Answers with the reviews it created, how many projects already had
		// theirs, and - for every project - the ones skipped for having no PM.
		[Allow(Role.Admin)]
		[Function("CompleteMonthReview")]
		public async Task<IActionResult> RunCompleteMonthReview(
			[HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "review/complete/")] HttpRequest req)
		{
			CompleteRequest request = JsonConvert.DeserializeObject<CompleteRequest>(
				await new StreamReader(req.Body).ReadToEndAsync());

			if (!DateOnly.TryParseExact((request?.Month ?? "") + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly from))
			{
				return Invalid(Errors.Reviews.MonthInvalid);
			}
			// With a day's grace, as the server runs on UTC.
			if (from > DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1))
			{
				return Invalid(Errors.Reviews.MonthNotStarted);
			}
			string month = from.ToString("yyyy-MM", CultureInfo.InvariantCulture);
			DateOnly to = from.AddMonths(1).AddDays(-1);
			string onlyProjectId = string.IsNullOrWhiteSpace(request.ProjectId) ? null : request.ProjectId.Trim();

			// One project: it has to be one that can be reviewed.
			if (onlyProjectId != null)
			{
				Project project = _projectRepo.Find(onlyProjectId);
				if (project == null)
				{
					return Invalid(Errors.Reviews.ProjectNotFound);
				}
				if (!IsBillable(project))
				{
					return Invalid(Errors.Reviews.ProjectNotBillable);
				}
				if (string.IsNullOrEmpty(project.ProjectManagerId))
				{
					return Invalid(Errors.Reviews.ProjectNoManager);
				}
			}

			// The month's time, with only what adding it up needs: everyone's, or
			// the one project's.
			List<TimeEntry> entries = onlyProjectId == null
				? _timeEntryRepo.GetHoursBetween(from, to)
				: _timeEntryRepo.GetFiltered(null, onlyProjectId, from, to, null, null, brief: true);
			ILookup<string, TimeEntry> byProject = entries
				.Where(e => !string.IsNullOrEmpty(e.ProjectId))
				.ToLookup(e => e.ProjectId);
			if (onlyProjectId != null && !byProject.Contains(onlyProjectId))
			{
				return Invalid(Errors.Reviews.ProjectNoHours);
			}

			return Ok(
				() =>
				{
					List<Project> withHours = _projectRepo.GetByIds(byProject.Select(g => g.Key))
						.Where(IsBillable)
						.ToList();
					List<Project> noManager = withHours.Where(p => string.IsNullOrEmpty(p.ProjectManagerId)).ToList();
					List<Project> toReview = withHours.Where(p => !string.IsNullOrEmpty(p.ProjectManagerId)).ToList();

					// Ones already sent for the month stay as they are: their PM may
					// be partway through, and regenerates them if need be.
					HashSet<string> already = _pendingReviewRepo.ProjectsWithReview(month, toReview.Select(p => p.Id));
					List<Project> fresh = toReview.Where(p => !already.Contains(p.Id)).ToList();

					Dictionary<string, ProjectPricing> pricing = _pricingService.ForProjects(fresh);
					ILookup<string, Expense> expenses = fresh.Count == 0
						? Enumerable.Empty<Expense>().ToLookup(e => e.ProjectId)
						: _expenseRepo.GetApprovedAmountsBetween(from, to).ToLookup(e => e.ProjectId ?? "");

					string me = _securityService.GetCurrentTeamMemberId();
					DateTime now = DateTime.UtcNow;
					List<PendingReview> created = fresh
						.Select(p => new PendingReview
						{
							Month = month,
							ProjectId = p.Id,
							ProjectManagerId = p.ProjectManagerId,
							Status = PendingReview.StatusPending,
							CreatedBy = me,
							CreatedAt = now,
							Totals = ReviewMath.Totals(byProject[p.Id], pricing[p.Id], expenses[p.Id]),
							Fingerprint = ReviewMath.Fingerprint(byProject[p.Id], pricing[p.Id]),
							Counted = ReviewMath.Snapshot(byProject[p.Id]),
							History = new List<ReviewEvent>
							{
								new ReviewEvent { Kind = ReviewEvent.KindCreated, By = me, At = now },
							},
						})
						.ToList();
					_pendingReviewRepo.InsertMany(created);

					_monthReviewRepo.RecordCompletion(month, new MonthReviewCompletion
					{
						By = me,
						At = now,
						ProjectId = onlyProjectId,
						Created = created.Count,
					});

					return new
					{
						month,
						created = created.Select(r => new
						{
							projectId = r.ProjectId,
							projectManagerId = r.ProjectManagerId,
							totals = r.Totals,
						}),
						alreadySent = already.Count,
						skippedNoManager = noManager.Select(p => new { id = p.Id, name = p.Name, fundingCode = p.FundingCode }),
					};
				},
				(result) => new
				{
					review = result
				});
		}

		// The reviews of the projects the signed-in person is PM of now -
		// whoever they were sent to, so a project's new PM gets its reviews:
		// those still waiting, the latest month first, then the approved ones
		// whose invoice is still a draft (from the last year), so they can
		// un-approve one. Co-PMs get none. Empty until an admin completes a
		// month for their projects.
		[Allow(Role.SignedIn)]
		[Function("GetMyReviews")]
		public async Task<IActionResult> RunGetMyReviews(
			[HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "review/mine/")] HttpRequest req)
		{
			string me = _securityService.GetCurrentTeamMemberId();
			return Ok(
				() =>
				{
					string since = DateTime.UtcNow.AddMonths(-12).ToString("yyyy-MM", CultureInfo.InvariantCulture);
					List<PendingReview> reviews = _pendingReviewRepo.ForProjects(_projectRepo.IdsLedBy(me), since);
					HashSet<string> drafts = _invoiceRepo.DraftIds(
						reviews.Where(r => r.Status == PendingReview.StatusApproved).Select(r => r.InvoiceId));
					return reviews
						.Where(r => r.Status == PendingReview.StatusPending || drafts.Contains(r.InvoiceId))
						.Select(Shape)
						.ToList();
				},
				(result) => new
				{
					reviews = result
				});
		}

		// Reviews' Done tab: the approved months of the projects the signed-in
		// person is PM of now - issued and paid ones too - for the 12 months
		// before ?before= (yyyy-MM; next month without it), the latest first,
		// with each one's invoice number and status, and whether there are
		// older ones (ask again with before = the returned `from`). Co-PMs get
		// none.
		[Allow(Role.SignedIn)]
		[Function("GetMyDoneReviews")]
		public async Task<IActionResult> RunGetMyDoneReviews(
			[HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "review/done/")] HttpRequest req)
		{
			string beforeText = req.Query["before"];
			DateOnly before;
			if (string.IsNullOrWhiteSpace(beforeText))
			{
				DateOnly today = DateOnly.FromDateTime(DateTime.UtcNow);
				before = new DateOnly(today.Year, today.Month, 1).AddMonths(1);
			}
			else if (!DateOnly.TryParseExact(beforeText.Trim() + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out before))
			{
				return Invalid(Errors.Reviews.MonthInvalid);
			}
			string beforeMonth = before.ToString("yyyy-MM", CultureInfo.InvariantCulture);
			string fromMonth = before.AddMonths(-12).ToString("yyyy-MM", CultureInfo.InvariantCulture);
			string me = _securityService.GetCurrentTeamMemberId();

			return Ok(
				() =>
				{
					HashSet<string> led = _projectRepo.IdsLedBy(me);
					List<PendingReview> reviews = _pendingReviewRepo.ApprovedForProjects(led, fromMonth, beforeMonth);
					Dictionary<string, object> invoices = _invoiceRepo
						.StatusesOf(reviews.Select(r => r.InvoiceId).Where(i => i != null))
						.ToDictionary(i => i.Id, i => (object)new { number = i.Number, status = InvoiceStatus(i) });
					return new
					{
						reviews = reviews.Select(Shape).ToList(),
						invoices,
						from = fromMonth,
						hasOlder = _pendingReviewRepo.AnyApprovedBefore(led, fromMonth),
					};
				},
				(result) => result);
		}

		// draft, issued, paid or cancelled.
		private static string InvoiceStatus(Invoice i) =>
			i.Cancelled ? "cancelled" : i.Paid ? "paid" : i.Issued ? "issued" : "draft";

		// The PM's Regenerate, after edits: the month's totals and fingerprint
		// worked out again from the entries as they are now. The review's PM
		// (or an admin), while it's pending.
		[Allow(Role.SignedIn)]
		[Function("RegenerateReview")]
		public async Task<IActionResult> RunRegenerateReview(
			[HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "review/{id}/regenerate/")] HttpRequest req, string id)
		{
			PendingReview review = _pendingReviewRepo.Find(id);
			if (review == null)
			{
				return Invalid(Errors.Reviews.NotFound);
			}
			string me = _securityService.GetCurrentTeamMemberId();
			if (!MayActOn(review, out Project project))
			{
				return Forbidden(Errors.Reviews.NotYours);
			}
			if (review.Status != PendingReview.StatusPending)
			{
				return Invalid(Errors.Reviews.NotPending);
			}
			if (project == null)
			{
				return Invalid(Errors.Reviews.ProjectNotFound);
			}
			return Ok(
				() => Recount(review, project, me, ReviewEvent.KindRegenerated),
				(result) => new
				{
					review = result
				});
		}

		// One review, for its page: its PM's, or any for an admin.
		[Allow(Role.SignedIn)]
		[Function("GetReview")]
		public async Task<IActionResult> RunGetReview(
			[HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "review/{id}/")] HttpRequest req, string id)
		{
			PendingReview review = _pendingReviewRepo.Find(id);
			if (review == null)
			{
				return Invalid(Errors.Reviews.NotFound);
			}
			if (!MayActOn(review, out _))
			{
				return Forbidden(Errors.Reviews.NotYours);
			}
			return Ok(
				() =>
				{
					// Its invoice's number and status, so the page knows whether
					// it can still be un-approved.
					Invoice invoice = string.IsNullOrEmpty(review.InvoiceId)
						? null
						: _invoiceRepo.StatusesOf(new[] { review.InvoiceId }).FirstOrDefault();
					return new
					{
						review = Shape(review),
						invoice = invoice == null ? null : new { number = invoice.Number, status = InvoiceStatus(invoice) },
					};
				},
				(result) => result);
		}

		// The PM's billable ticks on the review page: { changes: [{ id, billable:
		// true | false | null }] } - true bills the entry, false makes it free,
		// null follows its sub-task again. Only the project's entries in the
		// review's month that are still open (not locked or invoiced) change, in
		// one write per value. Then the review is added up again, as Regenerate
		// does, so its totals and fingerprint include them. The review's PM (or
		// an admin), while it's pending.
		[Allow(Role.SignedIn)]
		[Function("SetReviewBillable")]
		public async Task<IActionResult> RunSetReviewBillable(
			[HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "review/{id}/billable/")] HttpRequest req, string id)
		{
			BillableRequest request = JsonConvert.DeserializeObject<BillableRequest>(
				await new StreamReader(req.Body).ReadToEndAsync());
			List<BillableChange> changes = (request?.Changes ?? new List<BillableChange>())
				.Where(c => !string.IsNullOrWhiteSpace(c?.Id))
				.ToList();
			if (changes.Count > MaxBillableChanges)
			{
				return Invalid(Errors.Reviews.TooManyChanges);
			}

			PendingReview review = _pendingReviewRepo.Find(id);
			if (review == null)
			{
				return Invalid(Errors.Reviews.NotFound);
			}
			string me = _securityService.GetCurrentTeamMemberId();
			if (!MayActOn(review, out Project project))
			{
				return Forbidden(Errors.Reviews.NotYours);
			}
			if (review.Status != PendingReview.StatusPending)
			{
				return Invalid(Errors.Reviews.NotPending);
			}
			if (project == null)
			{
				return Invalid(Errors.Reviews.ProjectNotFound);
			}
			DateOnly from = DateOnly.ParseExact(review.Month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);
			DateOnly to = from.AddMonths(1).AddDays(-1);

			return Ok(
				() =>
				{
					// At most three writes: one for each of bill, free and follow.
					foreach (var group in changes.GroupBy(c => c.Billable))
					{
						_timeEntryRepo.SetBillableOverride(group.Select(c => c.Id), group.Key, project.Id, from, to);
					}
					return Recount(review, project, me, ReviewEvent.KindBillableSaved);
				},
				(result) => new
				{
					review = result
				});
		}

		private const int MaxBillableChanges = 5000;

		// An admin's Send back to PM, from the invoice a PM's Approve made:
		// { note: what to look at again }. The review is waiting for its PM
		// again, with the note; the project's month is unlocked so time and
		// ticks can change; and a draft is deleted - the PM's next Approve makes
		// a fresh one. An issued invoice has to be cancelled first, and then
		// stays on record as cancelled. Admins.
		[Allow(Role.Admin)]
		[Function("SendBackReview")]
		public async Task<IActionResult> RunSendBackReview(
			[HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "review/{id}/sendBack/")] HttpRequest req, string id)
		{
			SendBackRequest request = JsonConvert.DeserializeObject<SendBackRequest>(
				await new StreamReader(req.Body).ReadToEndAsync());
			string note = string.IsNullOrWhiteSpace(request?.Note) ? null : request.Note.Trim();
			if (note != null && note.Length > MaxNoteLength)
			{
				return Invalid(Errors.Reviews.NoteTooLong);
			}

			PendingReview review = _pendingReviewRepo.Find(id);
			if (review == null)
			{
				return Invalid(Errors.Reviews.NotFound);
			}
			if (review.Status != PendingReview.StatusApproved || string.IsNullOrEmpty(review.InvoiceId))
			{
				return Invalid(Errors.Reviews.NotSendable);
			}
			Invoice invoice = _invoiceRepo.Find(review.InvoiceId);
			// Issued and still out: cancel it first. Once cancelled it stays on
			// record, and the month can go back to the PM to be billed again.
			if (invoice != null && invoice.Issued && !invoice.Cancelled)
			{
				return Invalid(Errors.Reviews.InvoiceIssued);
			}
			bool draft = invoice != null && !invoice.Issued;
			DateOnly from = DateOnly.ParseExact(review.Month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);
			DateOnly to = from.AddMonths(1).AddDays(-1);

			return Ok(
				() =>
				{
					string me = _securityService.GetCurrentTeamMemberId();
					DateTime now = DateTime.UtcNow;
					// Sent back or reapproved in the meantime: left as it is.
					ReviewEvent sentBack = Happened(ReviewEvent.KindSentBack, me, now, note);
					if (!_pendingReviewRepo.SendBack(review.Id, review.InvoiceId, me, now, note, sentBack))
					{
						return Shape(_pendingReviewRepo.Find(review.Id));
					}
					review.History?.Add(sentBack);
					_timeEntryService.Lock(null, review.ProjectId, from, to, false);
					if (draft)
					{
						_invoiceRepo.Delete(invoice.Id);
					}
					review.Status = PendingReview.StatusPending;
					review.ApprovedBy = null;
					review.ApprovedAt = null;
					review.InvoiceId = null;
					review.SentBackBy = me;
					review.SentBackAt = now;
					review.SentBackNote = note;
					return Shape(review);
				},
				(result) => new
				{
					review = result
				});
		}

		private const int MaxNoteLength = 1000;

		// The PM's work completed for the month: as long as an invoice's.
		private const int MaxWorkCompletedLength = 4000;

		// The PM's Un-approve: { note: why, for the accountant }. While its
		// invoice is still a draft, the review is marked un-approved and the
		// draft's PM approval turned to changes asked, with the note - the draft
		// can't be issued then, and an admin sends it back to the PM (Send
		// back), which unlocks the month. Nothing is deleted, so an admin's work
		// on the draft isn't lost. A review approved without a draft (nothing to
		// bill) has nothing for an admin to look at, so it reopens straight
		// away: pending again, its month unlocked. The review's PM (or an
		// admin).
		[Allow(Role.SignedIn)]
		[Function("UnapproveReview")]
		public async Task<IActionResult> RunUnapproveReview(
			[HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "review/{id}/unapprove/")] HttpRequest req, string id)
		{
			SendBackRequest request = JsonConvert.DeserializeObject<SendBackRequest>(
				await new StreamReader(req.Body).ReadToEndAsync());
			string note = string.IsNullOrWhiteSpace(request?.Note) ? null : request.Note.Trim();
			if (note == null)
			{
				return Invalid(Errors.Reviews.NoteRequired);
			}
			if (note.Length > MaxNoteLength)
			{
				return Invalid(Errors.Reviews.NoteTooLong);
			}

			PendingReview review = _pendingReviewRepo.Find(id);
			if (review == null)
			{
				return Invalid(Errors.Reviews.NotFound);
			}
			string me = _securityService.GetCurrentTeamMemberId();
			if (!MayActOn(review, out _))
			{
				return Forbidden(Errors.Reviews.NotYours);
			}
			if (review.Status != PendingReview.StatusApproved)
			{
				return Invalid(Errors.Reviews.NotUnapprovable);
			}
			if (review.UnapprovedAt != null)
			{
				return Invalid(Errors.Reviews.AlreadyUnapproved);
			}
			Invoice invoice = string.IsNullOrEmpty(review.InvoiceId) ? null : _invoiceRepo.Find(review.InvoiceId);
			if (invoice != null && (invoice.Issued || invoice.Cancelled))
			{
				return Invalid(Errors.Reviews.NotUnapprovable);
			}
			(DateOnly from, DateOnly to) = ReviewMath.MonthDays(review.Month);

			return Ok(
				() =>
				{
					DateTime now = DateTime.UtcNow;
					if (invoice == null)
					{
						// No draft: reopened now, as a Send back would.
						if (_pendingReviewRepo.SendBack(review.Id, review.InvoiceId, me, now, note, Happened(ReviewEvent.KindUnapproved, me, now, note)))
						{
							_timeEntryService.Lock(null, review.ProjectId, from, to, false);
						}
						return Shape(_pendingReviewRepo.Find(review.Id));
					}
					if (_pendingReviewRepo.Unapprove(review.Id, invoice.Id, me, now, note, Happened(ReviewEvent.KindUnapproved, me, now, note)))
					{
						_invoiceRepo.SetApprovals(invoice.Id, PmApprovals(invoice, InvoiceApproval.StatusChangesRequested, note, now));
					}
					return Shape(_pendingReviewRepo.Find(review.Id));
				},
				(result) => new
				{
					review = result
				});
		}

		// The PM's approval back, after their Un-approve, while the draft is
		// still there: the review as it was, and the draft's PM approval
		// approved again. The review's PM (or an admin).
		[Allow(Role.SignedIn)]
		[Function("ReapproveReview")]
		public async Task<IActionResult> RunReapproveReview(
			[HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "review/{id}/reapprove/")] HttpRequest req, string id)
		{
			PendingReview review = _pendingReviewRepo.Find(id);
			if (review == null)
			{
				return Invalid(Errors.Reviews.NotFound);
			}
			string me = _securityService.GetCurrentTeamMemberId();
			if (!MayActOn(review, out _))
			{
				return Forbidden(Errors.Reviews.NotYours);
			}
			if (review.Status != PendingReview.StatusApproved || review.UnapprovedAt == null)
			{
				return Invalid(Errors.Reviews.NotUnapproved);
			}
			Invoice invoice = string.IsNullOrEmpty(review.InvoiceId) ? null : _invoiceRepo.Find(review.InvoiceId);

			return Ok(
				() =>
				{
					if (_pendingReviewRepo.Reapprove(review.Id, review.InvoiceId, Happened(ReviewEvent.KindReapproved, me, DateTime.UtcNow, null)) && invoice != null)
					{
						_invoiceRepo.SetApprovals(invoice.Id, PmApprovals(invoice, InvoiceApproval.StatusApproved, null, DateTime.UtcNow));
					}
					return Shape(_pendingReviewRepo.Find(review.Id));
				},
				(result) => new
				{
					review = result
				});
		}

		// The draft's approvals with its PM's set to `status` - there's the one,
		// from the PM's Approve.
		private static List<InvoiceApproval> PmApprovals(Invoice invoice, string status, string comment, DateTime at)
		{
			List<InvoiceApproval> approvals = invoice.Approvals ?? new List<InvoiceApproval>();
			foreach (InvoiceApproval a in approvals)
			{
				a.Status = status;
				a.Comment = comment;
				a.DecidedAt = at;
			}
			return approvals;
		}

		// Adds up the review's month again from its entries as they are now - its
		// totals and fingerprint - and saves them, while it's pending, with a
		// line in its history (`kind`: Regenerate or ticks saved): the totals
		// before and after, and which entries changed since the last count. A
		// Regenerate that changed nothing, right after another, is counted on
		// that one instead. Returns the review as the page shows it; one
		// approved in the meantime is left as it is, and sent back as it is.
		private object Recount(PendingReview review, Project project, string me, string kind)
		{
			DateOnly from = DateOnly.ParseExact(review.Month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);
			DateOnly to = from.AddMonths(1).AddDays(-1);
			List<TimeEntry> entries = _timeEntryRepo.GetFiltered(null, project.Id, from, to, null, null, brief: true);
			ProjectPricing pricing = _pricingService.ForProject(project);
			ReviewTotals totals = ReviewMath.Totals(entries, pricing, _expenseRepo.GetApprovedAmounts(project.Id, from, to));
			string fingerprint = ReviewMath.Fingerprint(entries, pricing);
			List<ReviewEntrySnap> counted = ReviewMath.Snapshot(entries);
			DateTime now = DateTime.UtcNow;

			// The fingerprint covers the entries and their prices; expenses aren't in it.
			bool unchanged = fingerprint == review.Fingerprint && totals.Expenses == (review.Totals?.Expenses ?? 0);
			(List<ReviewEntrySnap> was, List<ReviewEntryChange> changed, int more) = (review.Counted, null, 0);
			if (!unchanged && was != null)
			{
				(changed, more) = ReviewMath.Diff(was, counted, MaxHistoryEntries);
			}
			var happened = new ReviewEvent
			{
				Kind = kind,
				By = me,
				At = now,
				Before = unchanged ? null : review.Totals,
				After = unchanged ? null : totals,
				Entries = changed != null && changed.Count > 0 ? changed : null,
				MoreEntries = more,
				Unchanged = unchanged,
				Times = 1,
			};
			review.History ??= new List<ReviewEvent>();
			int repeatOf = -1;
			ReviewEvent last = review.History.LastOrDefault();
			if (kind == ReviewEvent.KindRegenerated && unchanged && last != null
				&& last.Kind == ReviewEvent.KindRegenerated && last.Unchanged)
			{
				repeatOf = review.History.Count - 1;
				happened.Times = Math.Max(1, last.Times) + 1;
			}

			if (!_pendingReviewRepo.Regenerate(review.Id, totals, fingerprint, me, now, counted, happened, repeatOf))
			{
				return Shape(_pendingReviewRepo.Find(review.Id));
			}
			review.Totals = totals;
			review.Fingerprint = fingerprint;
			review.RegeneratedBy = me;
			review.RegeneratedAt = now;
			review.Counted = counted;
			if (repeatOf >= 0)
			{
				last.Times = happened.Times;
				last.At = now;
				last.By = me;
			}
			else
			{
				review.History.Add(happened);
			}
			return Shape(review);
		}

		// A history line for a step with only who, when and maybe why.
		private static ReviewEvent Happened(string kind, string by, DateTime at, string note) =>
			new ReviewEvent { Kind = kind, By = by, At = at, Note = note };

		// The most entries one history line lists.
		private const int MaxHistoryEntries = 200;

		// The PM's Approve: { invoice: the month's draft invoice as their page
		// built it, or null when there's nothing to bill; note: why they changed
		// what's billable - required if they did }. What they changed
		// (ReviewMath.Changes) and the note are kept on the review and on the
		// draft's approval, for the accountant. Only if the month's
		// entries are still the ones the review was added up from (its
		// fingerprint) - otherwise it's to be regenerated and checked first. Then
		// it's approved, the project's time for the month locked so it stays as
		// approved, and the draft saved - already approved by the PM, for an
		// admin to issue on Invoices - and linked to the review. The draft bills
		// the whole project for the month, whatever was sent, and is checked as
		// New invoice checks one before anything is saved. If an invoice already
		// bills some of it, the review is approved without one. The review's PM
		// (or an admin), while it's pending.
		[Allow(Role.SignedIn)]
		[Function("ApproveReview")]
		public async Task<IActionResult> RunApproveReview(
			[HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "review/{id}/approve/")] HttpRequest req, string id)
		{
			string body = await new StreamReader(req.Body).ReadToEndAsync();
			ApproveRequest request = string.IsNullOrWhiteSpace(body) ? null : JsonConvert.DeserializeObject<ApproveRequest>(body);
			Invoice draft = request?.Invoice;
			string note = string.IsNullOrWhiteSpace(request?.Note) ? null : request.Note.Trim();
			if (note != null && note.Length > MaxNoteLength)
			{
				return Invalid(Errors.Reviews.NoteTooLong);
			}
			string workCompleted = string.IsNullOrWhiteSpace(request?.WorkCompleted) ? null : request.WorkCompleted.Trim();
			if (workCompleted != null && workCompleted.Length > MaxWorkCompletedLength)
			{
				return Invalid(Errors.Reviews.WorkCompletedTooLong);
			}

			PendingReview review = _pendingReviewRepo.Find(id);
			if (review == null)
			{
				return Invalid(Errors.Reviews.NotFound);
			}
			string me = _securityService.GetCurrentTeamMemberId();
			if (!MayActOn(review, out Project project))
			{
				return Forbidden(Errors.Reviews.NotYours);
			}
			if (review.Status != PendingReview.StatusPending)
			{
				return Invalid(Errors.Reviews.AlreadyApproved);
			}
			if (project == null)
			{
				return Invalid(Errors.Reviews.ProjectNotFound);
			}
			DateOnly from = DateOnly.ParseExact(review.Month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);
			DateOnly to = from.AddMonths(1).AddDays(-1);

			List<TimeEntry> entries = _timeEntryRepo.GetFiltered(null, project.Id, from, to, null, null, brief: true);
			ProjectPricing pricing = _pricingService.ForProject(project);
			if (ReviewMath.Fingerprint(entries, pricing) != review.Fingerprint)
			{
				return Invalid(Errors.Reviews.Changed);
			}
			// What the PM changed from the sub-tasks' flags: they say why.
			ReviewChanges changes = ReviewMath.Changes(entries, pricing);
			if (changes.Any && note == null)
			{
				return Invalid(Errors.Reviews.ApprovalNoteRequired);
			}

			// The draft: the review's project, all of it, for the review's month.
			string notInvoiced = null;
			if (draft != null)
			{
				draft.Id = null;
				draft.ProjectId = project.Id;
				draft.ProjectIds = new List<string> { project.Id };
				draft.ProjectTaskIds = new List<string>();
				draft.Month = to;
				draft.PeriodStart = null;
				draft.PeriodEnd = null;
				string invalid = _invoiceDrafts.PrepareNew(draft, _securityService.GetCurrentUserId(), out bool alreadyInvoiced);
				if (alreadyInvoiced)
				{
					notInvoiced = invalid;
					draft = null;
				}
				else if (invalid != null)
				{
					return Invalid(invalid);
				}
				else
				{
					// The PM's work completed, as the project's on the draft - for
					// its progress report. The admin can still change it there.
					// After PrepareNew, which starts a draft with none.
					draft.WorkCompleted = workCompleted == null
						? new List<InvoiceWorkNote>()
						: new List<InvoiceWorkNote> { new InvoiceWorkNote { ProjectId = project.Id, Text = workCompleted } };
				}
			}

			return Ok(
				() =>
				{
					DateTime now = DateTime.UtcNow;
					// Approved in the meantime: left as it is, and sent back as it is.
					ReviewEvent approvedLine = Happened(ReviewEvent.KindApproved, me, now, note);
					approvedLine.Changes = changes.Any ? changes : null;
					if (!_pendingReviewRepo.Approve(review.Id, me, now, changes, note, workCompleted, approvedLine))
					{
						return new { review = Shape(_pendingReviewRepo.Find(review.Id)), notInvoiced = (string)null };
					}
					_timeEntryService.Lock(null, project.Id, from, to, true);
					review.Status = PendingReview.StatusApproved;
					review.ApprovedBy = me;
					review.ApprovedAt = now;
					review.ApprovalChanges = changes;
					review.ApprovalNote = note;
					review.WorkCompleted = workCompleted;

					if (draft != null)
					{
						// Approved by the PM as they approved the review.
						draft.Approvals = new List<InvoiceApproval>
						{
							new InvoiceApproval
							{
								// Its PM now, who's approving it (or an admin for them).
								ProjectManagerId = project.ProjectManagerId ?? review.ProjectManagerId,
								ProjectIds = new List<string> { project.Id },
								Status = InvoiceApproval.StatusApproved,
								RequestedAt = now,
								RequestedBy = draft.CreatedBy,
								DecidedAt = now,
								Changes = changes.Any ? changes : null,
								Note = note,
							},
						};
						draft.ReviewId = review.Id;
						Invoice saved = _invoiceRepo.CreateNumbered(draft);
						_pendingReviewRepo.SetInvoice(review.Id, saved.Id);
						review.InvoiceId = saved.Id;
					}
					return new { review = Shape(review), notInvoiced };
				},
				(result) => result);
		}

		// Whether the caller may see and act on the review: an admin, or the
		// project's PM as it is now - asked of the project each time, not who
		// it was sent to (PendingReview.ProjectManagerId), so changing a
		// project's PM hands its reviews over. Co-PMs don't count. `project` is
		// the review's project, read for the check, or null if it's gone.
		private bool MayActOn(PendingReview review, out Project project)
		{
			project = _projectRepo.Find(review.ProjectId);
			if (_securityService.IsCurrentUserAdmin())
			{
				return true;
			}
			string me = _securityService.GetCurrentTeamMemberId();
			return project != null && !string.IsNullOrEmpty(me) && project.ProjectManagerId == me;
		}

		// A review as the Reviews page shows it - without its fingerprint.
		private static object Shape(PendingReview r)
		{
			return new
			{
				id = r.Id,
				month = r.Month,
				projectId = r.ProjectId,
				projectManagerId = r.ProjectManagerId,
				status = r.Status,
				totals = r.Totals,
				createdAt = r.CreatedAt,
				regeneratedAt = r.RegeneratedAt,
				approvedAt = r.ApprovedAt,
				invoiceId = r.InvoiceId,
				sentBackAt = r.SentBackAt,
				sentBackNote = r.SentBackNote,
				unapprovedAt = r.UnapprovedAt,
				unapprovedNote = r.UnapprovedNote,
				approvalChanges = r.ApprovalChanges,
				approvalNote = r.ApprovalNote,
				workCompleted = r.WorkCompleted,
				// Not read for the Reviews list - only for its page.
				history = r.History,
			};
		}

		private static bool IsBillable(Project project)
		{
			return project.Billable && project.ProjectType != Project.TypeNonBillable;
		}

		private class CompleteRequest
		{
			public string Month { get; set; }
			public string ProjectId { get; set; }
		}

		private class ApproveRequest
		{
			public Invoice Invoice { get; set; }

			// Why - required when the PM changed what's billable.
			public string Note { get; set; }

			// What the team did this month, for the progress report.
			public string WorkCompleted { get; set; }
		}

		private class SendBackRequest
		{
			public string Note { get; set; }
		}

		private class BillableRequest
		{
			public List<BillableChange> Changes { get; set; }
		}

		private class BillableChange
		{
			public string Id { get; set; }
			public bool? Billable { get; set; }
		}
	}
}
