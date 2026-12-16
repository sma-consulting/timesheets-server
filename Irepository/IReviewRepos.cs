using System;
using System.Collections.Generic;

namespace sma.plan
{
	internal interface IMonthReviewRepo
	{
		// Records a completion of the month's review - creating its MonthReview
		// the first time - in one write.
		void RecordCompletion(string month, MonthReviewCompletion completion);
	}

	internal interface IPendingReviewRepo
	{
		// Which of the projects already have a review for the month - only
		// their ids are read.
		HashSet<string> ProjectsWithReview(string month, IEnumerable<string> projectIds);

		// Saves new reviews in one write.
		void InsertMany(List<PendingReview> reviews);

		// The review, or null when there's no such review.
		PendingReview Find(string id);

		// The projects' reviews still pending, then their approved ones with a
		// draft invoice linked for months from `sinceMonth` ("2026-01") on -
		// each the latest month first, without fingerprints. In one read.
		List<PendingReview> ForProjects(IEnumerable<string> projectIds, string sinceMonth);

		// The projects' approved reviews for months from `fromMonth` up to (not
		// including) `beforeMonth`, the latest first - without fingerprints,
		// history or counted entries.
		List<PendingReview> ApprovedForProjects(IEnumerable<string> projectIds, string fromMonth, string beforeMonth);

		// Whether the project's review for the month ("2026-11") is approved -
		// its month locked. Counted up to one, on the project+month index.
		bool IsApproved(string projectId, string month);

		// Whether any of the projects has an approved review for a month before
		// `beforeMonth` - counted up to one.
		bool AnyApprovedBefore(IEnumerable<string> projectIds, string beforeMonth);

		// A count (Regenerate, ticks saved): the totals, fingerprint and
		// entries as counted saved again, and `happened` added to its history -
		// or, with `repeatOf` (an index in it, else -1), that Regenerate-with-
		// no-changes line given happened.Times and a new time instead. In one
		// write, only while it's still pending. False if it isn't.
		// Each write below adds its step to the history in the same write.
		bool Regenerate(string id, ReviewTotals totals, string fingerprint, string by, DateTime at,
			List<ReviewEntrySnap> counted, ReviewEvent happened, int repeatOf);

		// The PM's Approve, in one write - only while it's still pending. False
		// if it isn't.
		bool Approve(string id, string by, DateTime at, ReviewChanges changes, string note, string workCompleted, ReviewEvent happened);

		// Links the draft invoice the Approve made.
		void SetInvoice(string id, string invoiceId);

		// An admin's Send back, in one write - only while it's approved with
		// that draft invoice: pending again, its approval and invoice cleared,
		// with who sent it back, when and why. False if it isn't.
		bool SendBack(string id, string invoiceId, string by, DateTime at, string note, ReviewEvent happened);

		// The PM's Un-approve, in one write - only while it's approved with
		// that draft invoice and not already un-approved. False if it isn't.
		bool Unapprove(string id, string invoiceId, string by, DateTime at, string note, ReviewEvent happened);

		// The PM's approval back, after an Un-approve - only while it's still
		// approved with that draft invoice. False if it isn't.
		bool Reapprove(string id, string invoiceId, ReviewEvent happened);
	}
}
