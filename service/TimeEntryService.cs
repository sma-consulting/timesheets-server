using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace sma.plan
{
	internal class TimeEntryService : ITimeEntryService
	{
		private ITimeEntryRepo _repo;
		private ISecurityService _securityService;
		private IProjectAssignmentRepo _assignmentRepo;
		private IProjectSubTaskRepo _subTaskRepo;
		private IProjectTaskRepo _taskRepo;
		private IProjectService _projectService;
		private IInvoiceRepo _invoiceRepo;
		private IPendingReviewRepo _reviewRepo;

		public TimeEntryService(
			ITimeEntryRepo repo,
			ISecurityService securityService,
			IProjectAssignmentRepo assignmentRepo,
			IProjectSubTaskRepo subTaskRepo,
			IProjectTaskRepo taskRepo,
			IProjectService projectService,
			IInvoiceRepo invoiceRepo,
			IPendingReviewRepo reviewRepo)
		{
			_repo = repo;
			_securityService = securityService;
			_assignmentRepo = assignmentRepo;
			_subTaskRepo = subTaskRepo;
			_taskRepo = taskRepo;
			_projectService = projectService;
			_invoiceRepo = invoiceRepo;
			_reviewRepo = reviewRepo;
		}

		// Time billed on an issued invoice is locked - for admins too - so the
		// invoice always matches the hours behind it; so is time an admin locked
		// by hand (see Lock). Returns why, or null when the entry may change.
		// Cancelling the invoice, or unlocking, frees it. An open entry can't be
		// changed into a month its project's review has approved either (see
		// ApprovedMonthReason).
		//
		// `existing` is the entry as stored, already loaded by the caller: its
		// Invoiced flag says whether it's billed (issuing and cancelling set it),
		// so nothing more is read unless the
		// change is refused - and then only the invoice's number and month.
		//
		// `changed` is the entry as an update would save it, after Validate. A
		// save that changes nothing a person edits goes through: the Week grid
		// saves a cell every time it's left, edited or not.
		public string LockedReason(TimeEntry existing, TimeEntry changed = null)
		{
			if (existing == null)
			{
				return null;
			}

			if (changed != null
				&& existing.ProjectSubTaskId == changed.ProjectSubTaskId
				&& existing.TeamMemberId == OwnerFor(changed)
				&& existing.Date == changed.Date
				&& existing.Hours == changed.Hours
				&& (existing.Notes ?? "") == (changed.Notes ?? ""))
			{
				return null;
			}

			if (!existing.Invoiced && existing.LockedAt == null)
			{
				return changed == null ? null : ApprovedMonthReason(changed);
			}

			if (existing.Invoiced)
			{
				Invoice invoice = _invoiceRepo.FindNumber(existing.InvoiceId);
				if (invoice == null)
				{
					return "This time was billed on an issued invoice, so it can't be changed. To change it, cancel the invoice first.";
				}
				return string.Format(
					"This time was billed on invoice {0} ({1}), so it can't be changed. To change it, cancel the invoice first.",
					invoice.Number,
					invoice.Month.ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture));
			}
			return string.Format(
				"This time was locked by an admin on {0}, so it can't be changed. An admin can unlock it on Staff hours.",
				existing.LockedAt.Value.ToString("MMMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture));
		}

		// Approving a project's month locks the time in it (ReviewFunctions), but
		// only the entries there then - so time added to it later, or moved into
		// it, is refused here, for admins too, until the PM un-approves it.
		// Returns why, or null. `entry` is as it would be saved, after Validate
		// has filled in its project. One count of the review, on its index.
		public string ApprovedMonthReason(TimeEntry entry)
		{
			if (entry == null || string.IsNullOrWhiteSpace(entry.ProjectId) || entry.Date == default)
			{
				return null;
			}
			if (!_reviewRepo.IsApproved(entry.ProjectId, entry.Date.ToString("yyyy-MM", CultureInfo.InvariantCulture)))
			{
				return null;
			}
			return string.Format(
				"{0} has been approved for this project, so time can't be added to it. Ask the project's PM to un-approve the month first.",
				entry.Date.ToString("MMMM yyyy", CultureInfo.InvariantCulture));
		}

		// Locks - or, with `locked` false, unlocks - the time between two days,
		// for one person or everyone, on one project or all. Admins only (the
		// endpoint checks). Returns how many entries were changed.
		public long Lock(string teamMemberId, string projectId, DateOnly from, DateOnly to, bool locked)
		{
			return _repo.SetLocked(teamMemberId, projectId, from, to,
				locked ? DateTime.UtcNow : null, locked ? _securityService.GetCurrentUserId() : null);
		}

		// Assignment is project-level: being put on a project lets you book time
		// against any of its sub-tasks, and you pick which one yourself. So this
		// checks the assignment on the entry's project - which Validate has just
		// filled in from the sub-task, so the sub-task isn't read again here.
		// Admins are exempt so they can correct anyone's timesheet.
		public bool MayLogAgainst(string teamMemberId, string projectId)
		{
			if (_securityService.IsCurrentUserAdmin())
			{
				return true;
			}

			if (string.IsNullOrWhiteSpace(teamMemberId) ||
				string.IsNullOrWhiteSpace(projectId))
			{
				return false;
			}

			// Vacation, leave and stat holidays: anyone, without being assigned.
			if (_projectService.PaidTimeOffProjectIds().Contains(projectId))
			{
				return true;
			}

			return _assignmentRepo.IsAssigned(teamMemberId, projectId);
		}

		// Returns null when the entry is valid, otherwise the reason it isn't.
		// Applies to admins too: being an admin exempts you from the assignment
		// rule, not from recording sensible data.
		//
		// The sub-task is the authoritative end of the chain, so a blank project
		// or task id is filled in from it, but one that contradicts it is rejected
		// rather than silently corrected - that usually means a stale client.
		public string Validate(TimeEntry timeEntry)
		{
			if (timeEntry == null)
			{
				return "No time entry was sent.";
			}

			if (timeEntry.Date == default)
			{
				return "A date is required.";
			}

			if (timeEntry.Hours <= 0 || timeEntry.Hours > 24)
			{
				return "Hours must be more than 0 and at most 24.";
			}

			// Quarter, half or whole hours only. decimal keeps this exact - no
			// floating-point fuzz deciding whether 0.75 is a multiple of 0.25.
			if (timeEntry.Hours * 4 != decimal.Truncate(timeEntry.Hours * 4))
			{
				return "Hours must be in quarter-hour steps (e.g. 1, 1.25, 1.5, 1.75).";
			}

			if (string.IsNullOrWhiteSpace(timeEntry.ProjectSubTaskId))
			{
				return "Select a project, subproject and task.";
			}

			ProjectSubTask subTask = _subTaskRepo.Find(timeEntry.ProjectSubTaskId);

			if (subTask == null)
			{
				return "That task no longer exists.";
			}

			ProjectTask task = string.IsNullOrWhiteSpace(subTask.ProjectTaskId)
				? null
				: _taskRepo.Find(subTask.ProjectTaskId);

			if (task == null)
			{
				return "That task is not attached to a subproject.";
			}

			string projectId = string.IsNullOrWhiteSpace(subTask.ProjectId)
				? task.ProjectId
				: subTask.ProjectId;

			if (!string.IsNullOrWhiteSpace(timeEntry.ProjectTaskId) &&
				timeEntry.ProjectTaskId != task.Id)
			{
				return "That task does not belong to the selected subproject.";
			}

			if (!string.IsNullOrWhiteSpace(timeEntry.ProjectId) &&
				timeEntry.ProjectId != projectId)
			{
				return "That task does not belong to the selected project.";
			}

			timeEntry.ProjectTaskId = task.Id;
			timeEntry.ProjectId = projectId;
			return null;
		}

		// Non-admins always own what they write, whatever the client sent.
		public string OwnerFor(TimeEntry timeEntry)
		{
			var callerTeamMemberId = _securityService.GetCurrentTeamMemberId();

			if (!_securityService.IsCurrentUserAdmin())
			{
				return callerTeamMemberId;
			}

			return string.IsNullOrWhiteSpace(timeEntry.TeamMemberId)
				? callerTeamMemberId
				: timeEntry.TeamMemberId;
		}

		// A new entry starts its audit trail clean, whatever the client sent, so
		// the first snapshot an update takes records who created it and when.
		public TimeEntry Create(TimeEntry timeEntry)
		{
			timeEntry.TeamMemberId = OwnerFor(timeEntry);
			timeEntry.History = new List<TimeEntry>();
			timeEntry.LastModified = DateTime.UtcNow;
			timeEntry.ModifiedBy = _securityService.GetCurrentTeamMemberId();
			// Only issuing an invoice marks time invoiced, and only Lock locks it.
			timeEntry.Invoiced = false;
			timeEntry.InvoiceId = null;
			timeEntry.LockedAt = null;
			timeEntry.LockedBy = null;
			// Only the PM's review sets it.
			timeEntry.BillableOverride = null;
			return _repo.Insert(timeEntry);
		}

		// The update replaces the whole stored entry, and the client never sends
		// the audit fields - so they're carried over from what's stored rather
		// than taken from the request, then the old version goes onto History.
		// `existing` is the stored entry, already loaded by the caller.
		public TimeEntry Update(TimeEntry timeEntry, TimeEntry existing)
		{
			timeEntry.Id = existing.Id;
			timeEntry.TeamMemberId = OwnerFor(timeEntry);
			timeEntry.History = existing.History ?? new List<TimeEntry>();
			timeEntry.LastModified = existing.LastModified;
			timeEntry.ModifiedBy = existing.ModifiedBy;
			timeEntry.Invoiced = existing.Invoiced;
			timeEntry.InvoiceId = existing.InvoiceId;
			timeEntry.LockedAt = existing.LockedAt;
			timeEntry.LockedBy = existing.LockedBy;
			// The PM's say stays, unless the entry moved to another sub-task:
			// then it follows that one's flag until the PM looks again.
			timeEntry.BillableOverride = timeEntry.ProjectSubTaskId == existing.ProjectSubTaskId
				? existing.BillableOverride
				: null;

			if (!timeEntry.SameAs(existing))
			{
				timeEntry.History.Add(existing.AuditClone());
				timeEntry.LastModified = DateTime.UtcNow;
				timeEntry.ModifiedBy = _securityService.GetCurrentTeamMemberId();
			}

			return _repo.Replace(timeEntry);
		}

		// Guards updates and deletes of an entry that already exists: only its owner
		// or an admin. Without this an id is enough to overwrite or delete a
		// colleague's entry - and on an update OwnerFor would quietly reassign it to
		// whoever called. Project Managers do not pass this; see MayRead.
		// `existing` is the stored entry, already loaded by the caller.
		public bool MayWrite(TimeEntry existing)
		{
			if (_securityService.IsCurrentUserAdmin())
			{
				return true;
			}

			string callerTeamMemberId = _securityService.GetCurrentTeamMemberId();

			return existing != null
				&& !string.IsNullOrWhiteSpace(callerTeamMemberId)
				&& existing.TeamMemberId == callerTeamMemberId;
		}

		// The entry, or null when there's none: read once per request, then
		// handed to MayRead, MayWrite, LockedReason, Update and Delete.
		public TimeEntry Find(string id)
		{
			return _repo.Find(id);
		}

		public TimeEntry Delete(TimeEntry existing)
		{
			_repo.Remove(existing.Id);
			return existing;
		}

		// Reading is wider than writing: a Project Manager may read - never
		// change - anyone's time on a project they manage.
		public bool MayRead(TimeEntry existing)
		{
			if (MayWrite(existing))
			{
				return true;
			}

			return existing != null
				&& !string.IsNullOrWhiteSpace(existing.ProjectId)
				&& _projectService.ManagedProjectIds().Contains(existing.ProjectId);
		}

		// Admins see every timesheet so they can review and correct them. Everyone
		// else sees their own, plus - for Project Managers - their projects'
		// entries. An unresolved caller sees nothing rather than everything -
		// failing closed matters more here than a helpful fallback. Asked of the
		// database with the page's filters, so only what it shows is read.
		public List<TimeEntry> GetTimeEntries(string teamMemberId, string projectId, DateOnly? from, DateOnly? to,
			bool brief = false, bool uninvoicedOnly = false)
		{
			if (_securityService.IsCurrentUserAdmin())
			{
				return _repo.GetFiltered(teamMemberId, projectId, from, to, null, null, brief, uninvoicedOnly);
			}

			string callerTeamMemberId = _securityService.GetCurrentTeamMemberId();

			if (string.IsNullOrWhiteSpace(callerTeamMemberId))
			{
				return new List<TimeEntry>();
			}

			// Project Managers also get everyone's entries on the projects they
			// manage, so they can review them. MayWrite keeps those read-only.
			return _repo.GetFiltered(teamMemberId, projectId, from, to,
				callerTeamMemberId, _projectService.ManagedProjectIds(), brief, uninvoicedOnly);
		}
	}
}
