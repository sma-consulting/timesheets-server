using System;
using System.Collections.Generic;

namespace sma.plan
{
	internal interface IExpenseRepo
	{
		Expense Create(Expense data);
		Expense Delete(string id);
		Expense Get(string id);
		Expense Find(string id);
		Tuple<Expense, Expense> Update(Expense data);

		// The expenses with these ids.
		List<Expense> GetByIds(IEnumerable<string> ids);

		// The expenses matching every filter given - one team member's, on one
		// project, dated from/to (inclusive), with one status - each null to
		// leave it out.
		List<Expense> GetFiltered(string? teamMemberId, string? projectId, DateOnly? from, DateOnly? to, string? status = null);

		// For the company-wide expense report: the expenses dated from/to
		// (inclusive) that weren't rejected, on `projectIds` or on any project
		// (null), with only what adding them up needs - no notes or receipt.
		List<Expense> GetForReport(IEnumerable<string>? projectIds, DateOnly from, DateOnly to);

		// How many have this status - those waiting for review, for the menu.
		long CountByStatus(string status);

		// Approved, billable, not yet invoiced - on the projects, or on every
		// project when projectIds is null.
		List<Expense> GetUninvoicedBillable(IEnumerable<string>? projectIds);

		// Approved, reimbursable, not yet reimbursed - whatever the date.
		List<Expense> GetAwaitingReimbursement();

		// A project's approved expenses, dated from/to (each null to leave it
		// open), with only their amount, billable, subproject and date.
		List<Expense> GetApprovedAmounts(string projectId, DateOnly? from = null, DateOnly? to = null);

		// Every project's approved expenses between two days (inclusive), in one
		// read, with only their project, amount, billable and date - for a
		// month's reviews.
		List<Expense> GetApprovedAmountsBetween(DateOnly from, DateOnly to);

		// The expenses reimbursed in the batch.
		List<Expense> GetByReimbursementBatch(string batchId);
	}
}
