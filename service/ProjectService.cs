
using MongoDB.Bson;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace sma.plan
{
	internal class ProjectService : IProjectService
	{

		private IProjectRepo _repo;
		private ISecurityService _securityService;
		private IProjectAssignmentRepo _assignmentRepo;
		private ITeamMemberRepo _teamMemberRepo;
		private IProjectRoleRepo _roleRepo;
		private IInvoicePackageRepo _packageRepo;
		private IUserRepo _userRepo;

		public ProjectService(
			IProjectRepo repo,
			ISecurityService securityService,
			IProjectAssignmentRepo assignmentRepo,
			ITeamMemberRepo teamMemberRepo,
			IProjectRoleRepo roleRepo,
			IInvoicePackageRepo packageRepo,
			IUserRepo userRepo)
		{
			_repo = repo;
			_securityService = securityService;
			_assignmentRepo = assignmentRepo;
			_teamMemberRepo = teamMemberRepo;
			_roleRepo = roleRepo;
			_packageRepo = packageRepo;
			_userRepo = userRepo;
		}

		// Visibility is project-level even though assignments are made against
		// sub-tasks: one assignment anywhere in a project reveals the whole project.
		// Pruning sub-tasks here too would render a work breakdown full of holes
		// that nobody could tell apart from the real plan. What you may *book time
		// against* stays sub-task-level - see TimeEntryService.MayLogAgainst.
		//
		// Returns null when everything is visible, which is the admin case. That
		// spares callers a set lookup per row on the common path.
		private HashSet<string> AssignedProjectIds()
		{
			if (_securityService.IsCurrentUserAdmin())
			{
				return null;
			}

			string teamMemberId = _securityService.GetCurrentTeamMemberId();

			if (string.IsNullOrWhiteSpace(teamMemberId))
			{
				return new HashSet<string>();
			}

			// A project manager sees the projects they manage even when they are
			// not assigned to work on them.
			HashSet<string> visible = _assignmentRepo
				.GetByTeamMember(teamMemberId)
				.Select(a => a.ProjectId)
				.ToHashSet();
			// Everyone logs vacation, leave and stat holidays, so everyone sees
			// the paid hours off project without being assigned to it.
			visible.UnionWith(PaidTimeOffProjectIds());
			if (!TestingAsEmployee())
			{
				visible.UnionWith(ManagedBy(teamMemberId));
			}
			return visible;
		}

		// Testing as an employee on the sandbox: managing nothing, whatever the
		// projects say, so no PM views open.
		private bool TestingAsEmployee()
		{
			return _securityService.TestRole() == SandboxRoles.Employee;
		}

		private HashSet<string> ManagedBy(string teamMemberId)
		{
			return _repo.IdsManagedBy(teamMemberId);
		}

		// The projects the caller is Project Manager or co-PM of
		// (Project.ProjectManagerId, CoProjectManagerIds). Either gives read-only
		// access to everyone's time on those projects. What a PM may change -
		// their month's review - checks for the PM alone (ReviewFunctions).
		// Empty for someone who manages nothing, admins included - admins get
		// their access from being admin, not from this.
		public HashSet<string> ManagedProjectIds()
		{
			string teamMemberId = _securityService.GetCurrentTeamMemberId();

			return string.IsNullOrWhiteSpace(teamMemberId) || TestingAsEmployee()
				? new HashSet<string>()
				: ManagedBy(teamMemberId);
		}

		public bool MayView(string projectId)
		{
			HashSet<string> visible = AssignedProjectIds();
			return visible == null || visible.Contains(projectId);
		}

		// Tasks and sub-tasks hang off a project and so inherit its visibility.
		// Null means "no restriction".
		public HashSet<string> VisibleProjectIds()
		{
			return AssignedProjectIds();
		}

		public HashSet<string> PaidTimeOffProjectIds()
		{
			return _repo.IdsPaidTimeOff();
		}

		// Only PaidTimeOffSeed makes the paid hours off project, so a new project
		// is never one, whatever was sent.
		public Project Create(Project newProject)
		{
			newProject.PaidTimeOff = false;
			// Chosen afterwards, on the project's Rates card.
			newProject.RateListId = null;
			return _repo.Create(newProject);
		}

		// The rules for saving a project, shared by the website's endpoints and
		// Claude's create_project tool. Returns null when the project is valid,
		// otherwise the reason it isn't. Also tidies what it checks: trims text,
		// and derives Billable from the project type so the two can't disagree.
		public string Validate(Project project)
		{
			if (project == null)
			{
				return "No project was sent.";
			}

			project.ProjectType = string.IsNullOrWhiteSpace(project.ProjectType)
				? Project.TypeHourly
				: project.ProjectType.Trim();

			if (!Project.ProjectTypes.Contains(project.ProjectType))
			{
				return "Project type must be Hourly, LumpSum or NonBillable.";
			}

			if (project.StartDate.HasValue && project.EndDate.HasValue &&
				project.EndDate.Value < project.StartDate.Value)
			{
				return "The end date can't be before the start date.";
			}

			project.Status = string.IsNullOrWhiteSpace(project.Status) ? null : project.Status.Trim();
			if (project.Status != null && !Project.Statuses.Contains(project.Status))
			{
				return "Status must be In process, Finished, Cancelled or SMA.";
			}

			// Null is the default package. One that's been deleted since the
			// page loaded is refused rather than quietly dropped.
			project.InvoicePackageId = string.IsNullOrWhiteSpace(project.InvoicePackageId)
				? null
				: project.InvoicePackageId;
			if (project.InvoicePackageId != null && _packageRepo.Find(project.InvoicePackageId) == null)
			{
				return "That invoice package no longer exists. Choose another, or Default.";
			}

			project.Name = project.Name?.Trim();
			project.FundingCode = project.FundingCode?.Trim();
			project.Division = project.Division?.Trim();
			project.PoNumber = project.PoNumber?.Trim();
			project.Billable = project.ProjectType != Project.TypeNonBillable;

			// Co-PMs: real ids, once each, not the PM themselves. Left null
			// when none were sent, so a save that doesn't know about them
			// keeps the stored ones (Update).
			if (project.CoProjectManagerIds != null)
			{
				project.CoProjectManagerIds = project.CoProjectManagerIds
					.Where(id => ObjectId.TryParse(id, out _) && id != project.ProjectManagerId)
					.Distinct()
					.ToList();
				if (project.CoProjectManagerIds.Count > MaxCoProjectManagers)
				{
					return $"A project can have at most {MaxCoProjectManagers} co-project managers.";
				}
			}
			return null;
		}

		private const int MaxCoProjectManagers = 20;

		public Project CreateWithManager(Project project)
		{
			Project created = Create(project);
			AddManagerToTeam(created);
			return created;
		}

		// Naming someone Project Manager puts them on the project's team, as
		// Project Manager, if they aren't on it already.
		//
		// Someone already on the team keeps the role they have: the role sets
		// their billing rate, so it isn't changed behind the admin's back.
		// Replacing the PM doesn't take the old one off the team either - time
		// they've logged still needs their role to be priced.
		//
		// They also get the "pm" privilege, which keeps Projects and Reviews in
		// their menu. It stays if they're replaced as PM later.
		public void AddManagerToTeam(Project project)
		{
			string managerId = project?.ProjectManagerId;
			if (string.IsNullOrWhiteSpace(managerId) || string.IsNullOrWhiteSpace(project.Id))
			{
				return;
			}
			// Also skips the "Select project manager..." placeholder, which
			// isn't a real person.
			TeamMember manager = _teamMemberRepo.FindUserId(managerId);
			if (manager == null)
			{
				return;
			}
			if (!string.IsNullOrWhiteSpace(manager.UserId))
			{
				_userRepo.AddPrivilege(manager.UserId, User.ProjectManagerPrivilege);
			}
			if (_assignmentRepo.GetByProject(project.Id).Any(a => a.TeamMemberId == managerId))
			{
				return;
			}

			_assignmentRepo.Create(new ProjectAssignment
			{
				ProjectId = project.Id,
				TeamMemberId = managerId,
				ProjectRoleId = ProjectManagerRole().Id,
				StartDate = project.StartDate ?? DateOnly.FromDateTime(DateTime.UtcNow),
			});
		}

		// The Project Manager role from Settings - matched by its code (PM) or
		// its name - or, if there isn't one yet, a new one.
		private ProjectRole ProjectManagerRole()
		{
			return _roleRepo.GetProjectManager()
				?? _roleRepo.Create(new ProjectRole { Name = "Project Manager", Code = "PM" });
		}

		// PaidTimeOff stays as stored: the project page doesn't send it, and
		// saving there mustn't switch the paid hours off project off (or another
		// project on). So does the rate list, which is set on its own
		// (RateListFunctions) and may have changed since the page loaded.
		public Project Update(Project project)
		{
			Project stored = _repo.Get(project.Id);
			project.PaidTimeOff = stored.PaidTimeOff;
			project.RateListId = stored.RateListId;
			project.CoProjectManagerIds ??= stored.CoProjectManagerIds;
			return _repo.Update(project).Item2;
		}

		public Project Get(string id)
		{
			return _repo.Get(id);
		}

		public List<Project> GetAllProjects()
		{
			HashSet<string> visible = AssignedProjectIds();

			return visible == null
				? _repo.GetAll()
				: _repo.GetByIds(visible);
		}
	}
}
