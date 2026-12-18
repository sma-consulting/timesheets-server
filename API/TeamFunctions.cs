using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using MongoDB.Driver;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace sma.plan
{
	// The Team page, for admins: each staff member's hours over a span of days
	// (a week, usually), split into billable and not, with how many were time
	// off. One line per person - the Staff hours page has the day by day.
	//
	// Reads that span's entries once, plus the ids of the non-billable projects
	// and sub-tasks and of the time off sub-tasks. Hours are stored as text, so
	// they're added up here rather than by the database.
	internal class TeamFunctions : RequestHandler
	{
		private readonly ITimeEntryRepo _timeEntryRepo;
		private readonly ITeamMemberRepo _teamMemberRepo;
		private readonly IProjectRepo _projectRepo;
		private readonly IProjectSubTaskRepo _subTaskRepo;
		private readonly IProjectTaskRepo _taskRepo;
		private readonly ICustomerRepo _customerRepo;
		private readonly IUserRepo _userRepo;
		private readonly IProjectBillingRateRepo _rateRepo;
		private readonly IProjectAssignmentRepo _assignmentRepo;
		private readonly ISecurityService _securityService;
		private readonly DatabaseRepo<RateList> _listRepo = new DatabaseRepo<RateList>();

		public TeamFunctions(
			ITimeEntryRepo timeEntryRepo,
			ITeamMemberRepo teamMemberRepo,
			IProjectRepo projectRepo,
			IProjectSubTaskRepo subTaskRepo,
			IProjectTaskRepo taskRepo,
			ICustomerRepo customerRepo,
			IUserRepo userRepo,
			IProjectBillingRateRepo rateRepo,
			IProjectAssignmentRepo assignmentRepo,
			ISecurityService securityService)
		{
			_timeEntryRepo = timeEntryRepo;
			_teamMemberRepo = teamMemberRepo;
			_projectRepo = projectRepo;
			_subTaskRepo = subTaskRepo;
			_taskRepo = taskRepo;
			_customerRepo = customerRepo;
			_userRepo = userRepo;
			_rateRepo = rateRepo;
			_assignmentRepo = assignmentRepo;
			_securityService = securityService;
		}

		// team/{id}/profile/ - a person's Edit profile page: who they are and
		// their permissions, their rates on every rate list (each row with its
		// dates), and the projects they're assigned to, PM or co-PM of.
		[Allow(Role.Admin)]
		[Function("GetTeamMemberProfile")]
		public IActionResult RunGetTeamMemberProfile(
			[HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "team/{id}/profile/")] HttpRequest req, string id)
		{
			TeamMember member = _teamMemberRepo.Find(id);
			if (member == null)
			{
				return Invalid(Errors.TeamMembers.NotFound);
			}
			return Ok(() => Profile(member), (p) => p);
		}

		// team/{id}/permissions/ { admin: true, projectManager: false } - turns
		// the person's admin and PM privileges on or off, in one write; any
		// other privileges they have are kept. Nobody can take away their own
		// admin, so there's always someone left who can give it back.
		[Allow(Role.Admin)]
		[Function("SetTeamMemberPermissions")]
		public async Task<IActionResult> RunSetTeamMemberPermissions(
			[HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "team/{id}/permissions/")] HttpRequest req, string id)
		{
			bool? admin, projectManager;
			try
			{
				JObject body = JObject.Parse(await new StreamReader(req.Body).ReadToEndAsync());
				admin = body.Value<bool?>("admin");
				projectManager = body.Value<bool?>("projectManager");
			}
			catch (Exception)
			{
				admin = projectManager = null;
			}
			if (admin == null || projectManager == null)
			{
				return Invalid(Errors.TeamMembers.PermissionsInvalid);
			}

			TeamMember member = _teamMemberRepo.Find(id);
			if (member == null)
			{
				return Invalid(Errors.TeamMembers.NotFound);
			}
			User user = string.IsNullOrWhiteSpace(member.UserId) ? null : _userRepo.Find(member.UserId);
			if (user == null)
			{
				return Invalid(Errors.TeamMembers.NoLogin);
			}
			if (!admin.Value && user.Id == _securityService.GetCurrentUserId())
			{
				return Invalid(Errors.TeamMembers.OwnAdmin);
			}

			// Privileges are matched ignoring case (they were typed into the
			// database by hand), so every spelling of these two is replaced.
			List<string> privileges = (user.Privileges ?? new List<string>())
				.Where(p => !IsPrivilege(p, User.AdminPrivilege) && !IsPrivilege(p, User.ProjectManagerPrivilege))
				.ToList();
			if (admin.Value)
			{
				privileges.Add(User.AdminPrivilege);
			}
			if (projectManager.Value)
			{
				privileges.Add(User.ProjectManagerPrivilege);
			}

			return Ok(
				() =>
				{
					_userRepo.SetPrivileges(user.Id, privileges);
					return new { isAdmin = admin.Value, isProjectManager = projectManager.Value };
				},
				(p) => p);
		}

		private static bool IsPrivilege(string value, string privilege) =>
			string.Equals(value?.Trim(), privilege, StringComparison.OrdinalIgnoreCase);

		// One read each: their login, rate rows, assignments, the projects they
		// lead or co-lead, then the names of the lists, projects and clients.
		private object Profile(TeamMember member)
		{
			User user = string.IsNullOrWhiteSpace(member.UserId) ? null : _userRepo.Find(member.UserId);
			List<string> privileges = user?.Privileges ?? new List<string>();

			List<ProjectBillingRate> rates = _rateRepo.GetByTeamMember(member.Id);
			List<string> listIds = rates.Select(r => r.RateListId).Where(i => i != null).Distinct().ToList();
			Dictionary<string, string> listNames = listIds.Count == 0
				? new Dictionary<string, string>()
				: _listRepo.DBCollection
					.Find(Builders<RateList>.Filter.In(l => l.Id, listIds))
					.Project<RateList>(Builders<RateList>.Projection.Include(l => l.Name))
					.ToList()
					.ToDictionary(l => l.Id, l => l.Name);

			HashSet<string> led = _projectRepo.IdsLedBy(member.Id);
			HashSet<string> managed = _projectRepo.IdsManagedBy(member.Id);
			HashSet<string> assigned = _assignmentRepo.ProjectIdsOf(member.Id);
			List<Project> projects = _projectRepo.GetLabels(led.Concat(managed).Concat(assigned).Distinct());
			Dictionary<string, string> clients = _customerRepo.GetNames(projects.Select(p => p.CustomerId))
				.ToDictionary(c => c.Id, c => c.Name);

			return new
			{
				person = new
				{
					id = member.Id,
					name = member.Name,
					email = user?.Email,
					hasLogin = user != null,
					isAdmin = privileges.Any(p => IsPrivilege(p, User.AdminPrivilege)),
					isProjectManager = privileges.Any(p => IsPrivilege(p, User.ProjectManagerPrivilege)),
					isMe = user != null && user.Id == _securityService.GetCurrentUserId(),
				},
				rates = rates
					.Select(r => new
					{
						id = r.Id,
						rateListId = r.RateListId,
						rateList = r.RateListId == null ? null : listNames.GetValueOrDefault(r.RateListId),
						startDate = r.StartDate,
						endDate = r.EndDate,
						hourlyRate = r.HourlyRate,
					})
					.OrderBy(r => r.rateList ?? "", StringComparer.OrdinalIgnoreCase)
					.ThenByDescending(r => r.startDate)
					.ToList(),
				projects = projects
					.Select(p => new
					{
						id = p.Id,
						project = ProjectLabel(p),
						client = p.CustomerId == null ? null : clients.GetValueOrDefault(p.CustomerId),
						role = led.Contains(p.Id) ? "pm" : managed.Contains(p.Id) ? "coPm" : "assigned",
					})
					.OrderBy(p => p.project ?? "", StringComparer.OrdinalIgnoreCase)
					.ToList(),
			};
		}

		// "[493] VLW Construction Phase", or the name alone with no code.
		private static string ProjectLabel(Project project) =>
			string.IsNullOrWhiteSpace(project.FundingCode) ? project.Name : $"[{project.FundingCode}] {project.Name}";

		// team/{id}/hours/?from=2026-12-07&to=2026-12-13 - one person's page:
		// who they are, and each of their entries in the span with its project,
		// client, task and sub-task names, whether it's billable and whether it's
		// locked. The page adds them up itself (totals, days, breakdowns).
		[Allow(Role.Admin)]
		[Function("GetTeamMemberHours")]
		public async Task<IActionResult> RunGetTeamMemberHours(
			[HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "team/{id}/hours/")] HttpRequest req, string id)
		{
			ApiError badDates = ReadDateRange(req, out DateOnly? from, out DateOnly? to);
			if (badDates != null)
			{
				return Invalid(badDates);
			}
			if (from == null || to == null)
			{
				return Invalid(Errors.StaffHours.RangeRequired);
			}
			if (to.Value.DayNumber - from.Value.DayNumber + 1 > StaffHoursFunctions.MaxDays)
			{
				return Invalid(Errors.StaffHours.RangeTooLong);
			}

			TeamMember member = _teamMemberRepo.Find(id);
			if (member == null)
			{
				return Invalid(Errors.TeamMembers.NotFound);
			}

			return Ok(
				() => PersonHours(member, from.Value, to.Value),
				(p) => p);
		}

		// One read of the person's entries (only what adding up needs), then one
		// projected read each of the projects, tasks, sub-tasks and clients they
		// were on. Billable is the same rule as HoursBetween; locked is billed on
		// an issued invoice, or locked by an admin or an approved month.
		private object PersonHours(TeamMember member, DateOnly from, DateOnly to)
		{
			List<TimeEntry> entries = _timeEntryRepo.GetFiltered(member.Id, null, from, to, null, null, brief: true)
				.OrderBy(e => e.Date)
				.ToList();

			Dictionary<string, Project> projects = _projectRepo.GetLabels(entries.Select(e => e.ProjectId))
				.ToDictionary(p => p.Id);
			Dictionary<string, string> tasks = _taskRepo.GetNames(entries.Select(e => e.ProjectTaskId))
				.ToDictionary(t => t.Id, t => t.Name);
			Dictionary<string, ProjectSubTask> subTasks = _subTaskRepo.GetNames(entries.Select(e => e.ProjectSubTaskId))
				.ToDictionary(s => s.Id);
			Dictionary<string, string> clients = _customerRepo.GetNames(projects.Values.Select(p => p.CustomerId))
				.ToDictionary(c => c.Id, c => c.Name);

			string email = string.IsNullOrWhiteSpace(member.UserId) ? null : _userRepo.Find(member.UserId)?.Email;

			return new
			{
				person = new
				{
					id = member.Id,
					name = member.Name,
					email,
					weeklyCapacity = member.WeeklyCapacity,
				},
				entries = entries.Select(e =>
				{
					Project project = projects.GetValueOrDefault(e.ProjectId ?? "");
					ProjectSubTask subTask = subTasks.GetValueOrDefault(e.ProjectSubTaskId ?? "");
					bool billable = project?.ProjectType != Project.TypeNonBillable
						&& (e.BillableOverride ?? subTask?.Billable ?? true);
					return new
					{
						id = e.Id,
						date = e.Date,
						hours = e.Hours,
						billable,
						locked = e.Invoiced || e.LockedAt != null,
						projectId = e.ProjectId,
						project = project == null ? null : ProjectLabel(project),
						client = project?.CustomerId == null ? null : clients.GetValueOrDefault(project.CustomerId),
						taskId = e.ProjectTaskId,
						task = tasks.GetValueOrDefault(e.ProjectTaskId ?? ""),
						subTaskId = e.ProjectSubTaskId,
						subTask = subTask?.Name,
					};
				}).ToList(),
			};
		}

		// team/hours/?from=2026-12-14&to=2026-12-20
		[Allow(Role.Admin)]
		[Function("GetTeamHours")]
		public async Task<IActionResult> RunGetTeamHours(
			[HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "team/hours/")] HttpRequest req)
		{
			ApiError badDates = ReadDateRange(req, out DateOnly? from, out DateOnly? to);
			if (badDates != null)
			{
				return Invalid(badDates);
			}
			if (from == null || to == null)
			{
				return Invalid(Errors.StaffHours.RangeRequired);
			}
			if (to.Value.DayNumber - from.Value.DayNumber + 1 > StaffHoursFunctions.MaxDays)
			{
				return Invalid(Errors.StaffHours.RangeTooLong);
			}

			return Ok(
				() => HoursBetween(from.Value, to.Value),
				(s) => new
				{
					staff = s
				});
		}

		// Staff are the team members with a sign-in; planning placeholders have
		// none. Everyone's listed, with or without hours.
		//
		// Billable is the rule the invoices use (ProjectPricing.IsBillable):
		// never on a non-billable project; otherwise the PM's tick if they gave
		// one (BillableOverride), else the sub-task's.
		private object HoursBetween(DateOnly from, DateOnly to)
		{
			HashSet<string> nonBillableProjects = _projectRepo.NonBillableIds();
			HashSet<string> nonBillableSubTasks = _subTaskRepo.NonBillableIds();
			HashSet<string> timeOff = _subTaskRepo.GetTimeOff().Select(s => s.Id).ToHashSet();

			bool IsBillable(TimeEntry e) =>
				!nonBillableProjects.Contains(e.ProjectId ?? "")
				&& (e.BillableOverride ?? !nonBillableSubTasks.Contains(e.ProjectSubTaskId ?? ""));

			ILookup<string, TimeEntry> byPerson = _timeEntryRepo.GetHoursBetween(from, to)
				.Where(e => e.TeamMemberId != null)
				.ToLookup(e => e.TeamMemberId);

			return _teamMemberRepo.GetStaff()
				.Where(m => !string.IsNullOrWhiteSpace(m.UserId))
				.Select(m => new
				{
					id = m.Id,
					name = m.Name,
					hours = byPerson[m.Id].Sum(e => e.Hours),
					billableHours = byPerson[m.Id].Where(IsBillable).Sum(e => e.Hours),
					timeOffHours = byPerson[m.Id].Where(e => timeOff.Contains(e.ProjectSubTaskId ?? "")).Sum(e => e.Hours),
				})
				.OrderBy(p => p.name, StringComparer.OrdinalIgnoreCase)
				.ToList();
		}
	}
}
