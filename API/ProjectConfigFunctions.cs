using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using MongoDB.Driver.Core.Events;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Claims;
using System.Text;
using System.Threading.Tasks;

namespace sma.plan
{
	internal class ProjectConfigFunctions : RequestHandler
	{

        private readonly IProjectService _projectService;
        private readonly IProjectFinancialsRepo _financialsRepo;
        private readonly ISecurityService _securityService;
        private readonly ITimeEntryRepo _timeEntryRepo;
        private readonly IExpenseRepo _expenseRepo;
        private readonly IProjectSubTaskRepo _subTaskRepo;
        private readonly IProjectTaskRepo _taskRepo;
        private readonly IProjectRepo _projectRepo;
        private readonly IPricingService _pricingService;
        private readonly ILogger<ProjectConfigFunctions> _logger;

        public ProjectConfigFunctions(
            IProjectService projectService,
            IProjectFinancialsRepo financialsRepo,
            ISecurityService securityService,
            ITimeEntryRepo timeEntryRepo,
            IExpenseRepo expenseRepo,
            IProjectSubTaskRepo subTaskRepo,
            IProjectTaskRepo taskRepo,
            IProjectRepo projectRepo,
            IPricingService pricingService,
            ILogger<ProjectConfigFunctions> logger)
        {
            _projectRepo = projectRepo;
            _projectService = projectService;
            _financialsRepo = financialsRepo;
            _securityService = securityService;
            _timeEntryRepo = timeEntryRepo;
            _expenseRepo = expenseRepo;
            _subTaskRepo = subTaskRepo;
            _taskRepo = taskRepo;
            _pricingService = pricingService;
            _logger = logger;
        }

        // The project, for its page's figures: admins any, a project manager
        // their own. Null, with why in `refused`, when it can't be had.
        private Project ProjectForFigures(string id, out IActionResult refused)
        {
            refused = null;
            if (!_securityService.IsCurrentUserAdmin() && !_projectService.ManagedProjectIds().Contains(id))
            {
                refused = Forbidden();
                return null;
            }
            Project project = _projectRepo.Find(id);
            if (project == null)
            {
                refused = Invalid("That project doesn't exist.");
            }
            return project;
        }

        // The project page's figures: its hours, all time, billable and not -
        // as PricingService decides - and its approved expenses, billable and
        // not. Added up here, so the page gets four numbers rather than every
        // entry. Admins, and the project's manager.
        [Allow(Role.SignedIn)]
        [Function("GetProjectSummary")]
        public async Task<IActionResult> RunGetProjectSummary(
            [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "project/{id}/summary/")] HttpRequest req, string id)
        {
            Project project = ProjectForFigures(id, out IActionResult refused);
            if (project == null)
            {
                return refused;
            }

            return Ok(
                () =>
                {
                    ProjectPricing pricing = _pricingService.ForProject(project);

                    decimal billableHours = 0, nonBillableHours = 0;
                    foreach (TimeEntry entry in _timeEntryRepo.GetHoursOnProject(id))
                    {
                        if (pricing.IsBillable(entry))
                            billableHours += entry.Hours;
                        else
                            nonBillableHours += entry.Hours;
                    }

                    decimal billableExpenses = 0, nonBillableExpenses = 0;
                    foreach (Expense expense in _expenseRepo.GetApprovedAmounts(id))
                    {
                        if (expense.Billable)
                            billableExpenses += expense.Amount;
                        else
                            nonBillableExpenses += expense.Amount;
                    }

                    return new
                    {
                        hours = new { billable = billableHours, nonBillable = nonBillableHours },
                        expenses = new { billable = billableExpenses, nonBillable = nonBillableExpenses },
                    };
                },
                (summary) => new
                {
                    summary
                });
        }

        // The project page's budget progress chart: its time, all of it, priced
        // by PricingService - the same as the Tasks tab - and added up by
        // week (from Monday), with each week's approved expenses. Every week
        // from the first with time or an expense to the last is listed, with
        // or without any, so the page can run its totals along them. Admins,
        // and the project's manager.
        [Allow(Role.SignedIn)]
        [Function("GetProjectProgress")]
        public async Task<IActionResult> RunGetProjectProgress(
            [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "project/{id}/progress/")] HttpRequest req, string id)
        {
            Project project = ProjectForFigures(id, out IActionResult refused);
            if (project == null)
            {
                return refused;
            }

            return Ok(
                () =>
                {
                    ProjectPricing pricing = _pricingService.ForProject(project);
                    List<TimeEntry> entries = _timeEntryRepo.GetFiltered(null, id, null, null, null, null, brief: true);
                    // Its approved expenses too - the project page's internal
                    // costs - for the Revenue & costs chart.
                    List<Expense> expenses = _expenseRepo.GetApprovedAmounts(id);
                    if (entries.Count == 0 && expenses.Count == 0)
                    {
                        return new { by = "week", buckets = new List<object>() };
                    }

                    var dates = entries.Select(e => e.Date).Concat(expenses.Select(e => e.Date)).ToList();
                    DateOnly first = dates.Min();
                    DateOnly last = dates.Max();
                    DateOnly Start(DateOnly d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7));
                    DateOnly Next(DateOnly d) => d.AddDays(7);

                    var expensesByWeek = new Dictionary<DateOnly, decimal>();
                    foreach (Expense expense in expenses)
                    {
                        DateOnly start = Start(expense.Date);
                        expensesByWeek[start] = expensesByWeek.GetValueOrDefault(start) + expense.Amount;
                    }

                    var totals = new Dictionary<DateOnly, PricedTotal>();
                    foreach (TimeEntry entry in entries)
                    {
                        DateOnly start = Start(entry.Date);
                        if (!totals.TryGetValue(start, out PricedTotal total))
                        {
                            total = new PricedTotal();
                            totals[start] = total;
                        }
                        total.Add(pricing.Price(entry));
                    }

                    var buckets = new List<object>();
                    for (DateOnly start = Start(first); start <= last; start = Next(start))
                    {
                        PricedTotal t = totals.GetValueOrDefault(start) ?? new PricedTotal();
                        buckets.Add(new
                        {
                            start = start.ToString("yyyy-MM-dd"),
                            end = Next(start).AddDays(-1).ToString("yyyy-MM-dd"),
                            figures = Figures(t),
                            expenses = expensesByWeek.GetValueOrDefault(start),
                        });
                    }
                    return new { by = "week", buckets };
                },
                (progress) => new
                {
                    progress
                });
        }

        // The project page's Tasks tab: its time between ?from= and ?to=
        // (yyyy-MM-dd, each optional - all time without them), priced by
        // PricingService and added up by task, then by the people working on
        // it - hours, billable hours, what they're worth and billable hours
        // with no rate - and each task's approved expenses. Its sub-tasks are
        // folded into it. Every task is listed, with or without time. Time or
        // expenses on no task come under one with a null id. Admins, and the
        // project's manager.
        [Allow(Role.SignedIn)]
        [Function("GetProjectTaskFigures")]
        public async Task<IActionResult> RunGetProjectTaskFigures(
            [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "project/{id}/tasks/")] HttpRequest req, string id)
        {
            ApiError badDates = ReadDateRange(req, out DateOnly? from, out DateOnly? to);
            if (badDates != null)
            {
                return Invalid(badDates);
            }
            Project project = ProjectForFigures(id, out IActionResult refused);
            if (project == null)
            {
                return refused;
            }

            return Ok(
                () =>
                {
                    ProjectPricing pricing = _pricingService.ForProject(project);
                    Dictionary<string, ProjectTask> taskById = _taskRepo.GetByProjects(new[] { id }).ToDictionary(t => t.Id);
                    Dictionary<string, ProjectSubTask> subTaskById = _subTaskRepo
                        .GetInProjects(new[] { id }, taskById.Keys)
                        .ToDictionary(s => s.Id);

                    // task -> person, each with its total.
                    var tasks = new Dictionary<string, (PricedTotal Total, Dictionary<string, PricedTotal> People)>();
                    var total = new PricedTotal();
                    List<TimeEntry> entries = _timeEntryRepo.GetFiltered(null, id, from, to, null, null, brief: true);
                    foreach (TimeEntry entry in entries)
                    {
                        PricedEntry priced = pricing.Price(entry);
                        total.Add(priced);

                        // A sub-task's own task wins over what the entry says.
                        string taskId = (subTaskById.TryGetValue(entry.ProjectSubTaskId ?? "", out ProjectSubTask sub) ? sub.ProjectTaskId : null)
                            ?? entry.ProjectTaskId ?? "";
                        if (!tasks.TryGetValue(taskId, out var task))
                        {
                            task = (new PricedTotal(), new Dictionary<string, PricedTotal>());
                            tasks[taskId] = task;
                        }
                        task.Total.Add(priced);
                        string personId = entry.TeamMemberId ?? "";
                        if (!task.People.TryGetValue(personId, out PricedTotal person))
                        {
                            person = new PricedTotal();
                            task.People[personId] = person;
                        }
                        person.Add(priced);
                    }

                    // Approved expenses in the same dates, by task.
                    var expensesByTask = new Dictionary<string, decimal>();
                    decimal expenses = 0;
                    foreach (Expense expense in _expenseRepo.GetApprovedAmounts(id, from, to))
                    {
                        string taskId = expense.ProjectTaskId ?? "";
                        expensesByTask[taskId] = expensesByTask.GetValueOrDefault(taskId) + expense.Amount;
                        expenses += expense.Amount;
                    }
                    // Every task on the project, as Harvest lists them - one with
                    // no time or expenses yet shows as nothing - and any with
                    // expenses but no time.
                    foreach (string taskId in taskById.Keys.Concat(expensesByTask.Keys).Where(k => !tasks.ContainsKey(k)).ToList())
                    {
                        tasks[taskId] = (new PricedTotal(), new Dictionary<string, PricedTotal>());
                    }

                    string NullIfEmpty(string s) => s == "" ? null : s;

                    return new
                    {
                        total = new
                        {
                            hours = total.Hours,
                            billableHours = total.BillableHours,
                            amount = total.Amount,
                            unpricedHours = total.UnpricedHours,
                            expenses,
                        },
                        tasks = tasks.Select(t => new
                        {
                            id = NullIfEmpty(t.Key),
                            name = taskById.TryGetValue(t.Key, out ProjectTask task) ? task.Name : null,
                            figures = Figures(t.Value.Total),
                            expenses = expensesByTask.GetValueOrDefault(t.Key),
                            people = t.Value.People.Select(p => new
                            {
                                teamMemberId = NullIfEmpty(p.Key),
                                figures = Figures(p.Value),
                            }),
                        }),
                    };
                },
                (figures) => new
                {
                    figures
                });
        }

        // A priced total, as the Tasks and Sub-tasks tabs show one.
        private static object Figures(PricedTotal t) => new
        {
            hours = t.Hours,
            billableHours = t.BillableHours,
            amount = t.Amount,
            unpricedHours = t.UnpricedHours,
        };

        // The project page's Sub-tasks tab: its time between ?from= and ?to=
        // (yyyy-MM-dd, each optional), priced by PricingService and added up
        // by sub-task, then by person, in two lists - the billable sub-tasks
        // and the non-billable ones (or every one, on a non-billable project)
        // - each with its total. Billable or not is each entry's: its
        // sub-task's own flag, from Harvest's task assignments, unless a PM
        // ticked it otherwise on a review. In each list the sub-tasks come
        // grouped by their task, each group with its subtotal. Every sub-task
        // is listed, with or without time; time on no sub-task, or a sub-task
        // on no task, comes under a null id. Admins, and the project's
        // manager.
        [Allow(Role.SignedIn)]
        [Function("GetProjectSubTaskFigures")]
        public async Task<IActionResult> RunGetProjectSubTaskFigures(
            [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "project/{id}/subtasks/")] HttpRequest req, string id)
        {
            ApiError badDates = ReadDateRange(req, out DateOnly? from, out DateOnly? to);
            if (badDates != null)
            {
                return Invalid(badDates);
            }
            Project project = ProjectForFigures(id, out IActionResult refused);
            if (project == null)
            {
                return refused;
            }

            return Ok(
                () =>
                {
                    ProjectPricing pricing = _pricingService.ForProject(project);
                    Dictionary<string, ProjectTask> taskById = _taskRepo.GetByProjects(new[] { id }).ToDictionary(t => t.Id);
                    Dictionary<string, ProjectSubTask> subTaskById = _subTaskRepo
                        .GetInProjects(new[] { id }, taskById.Keys)
                        .ToDictionary(s => s.Id);

                    // (billable, sub-task) -> person, each with its total; and
                    // each list's. An entry goes in the list its own billable
                    // state says - a PM can make one free on a billable
                    // sub-task (TimeEntry.BillableOverride) - so a sub-task
                    // can be in both.
                    var subTasks = new Dictionary<(bool Billable, string Id), (PricedTotal Total, Dictionary<string, PricedTotal> People)>();
                    var listTotals = new Dictionary<bool, PricedTotal> { [true] = new PricedTotal(), [false] = new PricedTotal() };
                    // Each task's subtotal in each list: (billable, task id).
                    var groupTotals = new Dictionary<(bool, string), PricedTotal>();
                    string TaskOf(string subTaskId) =>
                        subTaskById.TryGetValue(subTaskId, out ProjectSubTask s) && s.ProjectTaskId != null && taskById.ContainsKey(s.ProjectTaskId)
                            ? s.ProjectTaskId
                            : "";
                    foreach (TimeEntry entry in _timeEntryRepo.GetFiltered(null, id, from, to, null, null, brief: true))
                    {
                        PricedEntry priced = pricing.Price(entry);
                        string subTaskId = entry.ProjectSubTaskId ?? "";
                        bool billable = pricing.IsBillable(entry);
                        listTotals[billable].Add(priced);
                        var groupKey = (billable, TaskOf(subTaskId));
                        if (!groupTotals.TryGetValue(groupKey, out PricedTotal group))
                        {
                            group = new PricedTotal();
                            groupTotals[groupKey] = group;
                        }
                        group.Add(priced);
                        if (!subTasks.TryGetValue((billable, subTaskId), out var subTask))
                        {
                            subTask = (new PricedTotal(), new Dictionary<string, PricedTotal>());
                            subTasks[(billable, subTaskId)] = subTask;
                        }
                        subTask.Total.Add(priced);
                        string personId = entry.TeamMemberId ?? "";
                        if (!subTask.People.TryGetValue(personId, out PricedTotal person))
                        {
                            person = new PricedTotal();
                            subTask.People[personId] = person;
                        }
                        person.Add(priced);
                    }

                    // A sub-task with no time yet shows once, as nothing, in
                    // the list its own flag says.
                    var withTime = subTasks.Keys.Select(k => k.Id).ToHashSet();
                    foreach (string subTaskId in subTaskById.Keys.Where(k => !withTime.Contains(k)))
                    {
                        subTasks[(pricing.IsBillable(subTaskId), subTaskId)] = (new PricedTotal(), new Dictionary<string, PricedTotal>());
                    }

                    string NullIfEmpty(string s) => s == "" ? null : s;
                    object List(bool billable) => new
                    {
                        total = Figures(listTotals[billable]),
                        groups = subTasks
                            .Where(s => s.Key.Billable == billable)
                            .GroupBy(s => TaskOf(s.Key.Id))
                            .Select(g => new
                            {
                                taskId = NullIfEmpty(g.Key),
                                taskName = taskById.TryGetValue(g.Key, out ProjectTask task) ? task.Name : null,
                                total = Figures(groupTotals.GetValueOrDefault((billable, g.Key)) ?? new PricedTotal()),
                                subTasks = g.Select(s => new
                                {
                                    id = NullIfEmpty(s.Key.Id),
                                    name = subTaskById.TryGetValue(s.Key.Id, out ProjectSubTask sub) ? sub.Name : null,
                                    figures = Figures(s.Value.Total),
                                    people = s.Value.People.Select(p => new
                                    {
                                        teamMemberId = NullIfEmpty(p.Key),
                                        figures = Figures(p.Value),
                                    }),
                                }).ToList(),
                            })
                            .ToList(),
                    };

                    return new
                    {
                        billable = List(true),
                        nonBillable = List(false),
                    };
                },
                (figures) => new
                {
                    figures
                });
        }

        [Allow(Role.Admin)]
        [Function("CreateProject")]
        public async Task<IActionResult> RunCreateProject(
            [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "project/")] HttpRequest req)
        {
            Project project = JsonConvert.DeserializeObject<Project>(
                await new StreamReader(req.Body).ReadToEndAsync());

            string invalid = _projectService.Validate(project);
            if (invalid != null)
            {
                return Invalid(invalid);
            }

            return Ok(
                () => _projectService.CreateWithManager(project),
                (p) => new
                {
                    project = p
                });
        }


        [Allow(Role.Admin)]
        [Function("DeleteProject")]
        public async Task<IActionResult> RunDeleteProject(
            [HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = "project/{id}/")] HttpRequest req, string id)
        {
            // Everyone's vacation, leave and stat holidays are logged to it.
            if (_projectService.PaidTimeOffProjectIds().Contains(id))
            {
                return Invalid(Errors.Projects.PaidTimeOffNotDeletable);
            }

            return Ok(
                () =>
                {
                    Project deleted = (new DatabaseRepo<Project>()).Delete(id);
                    // Its financials go with it.
                    _financialsRepo.DeleteByProject(id);
                    return deleted;
                },
                (p) => new
                {
                    deletedProject = p
                });
        }


        [Allow(Role.SignedIn)]
        [Function("GetProject")]
        public async Task<IActionResult> RunGetProject(
            [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "project/{id}/")] HttpRequest req, string id)
        {
            if (!_projectService.MayView(id))
            {
                return Forbidden("You are not assigned to that project.");
            }

            return Ok(
                () => _projectService.Get(id),
                (p) => new
                {
                    project = p
                });
        }


        [Allow(Role.Admin)]
        [Function("UpdateProject")]
        public async Task<IActionResult> RunUpdateProject(
            [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "project/{id}/update/")] HttpRequest req, string id)
        {
            Project project = JsonConvert.DeserializeObject<Project>(
                await new StreamReader(req.Body).ReadToEndAsync());
            project.Id = id;

            string invalid = _projectService.Validate(project);
            if (invalid != null)
            {
                return Invalid(invalid);
            }

            return Ok(
                () =>
                {
                    // Saving replaces the whole project document, which would drop
                    // financials still kept on it from before they had their own -
                    // so they're copied across first.
                    _financialsRepo.EnsureFromLegacy(id);
                    Project updated = _projectService.Update(project);
                    _projectService.AddManagerToTeam(project);
                    return updated;
                },
                (res) => new
                {
                    newProject = res
                });
        }


        [Allow(Role.SignedIn)]
        [Function("GetAllProject")]
        public async Task<IActionResult> RunGetAllProject(
            [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "project/")] HttpRequest req)
        {
            return Ok(
                () => _projectService.GetAllProjects(),
                (p) => new
                {
                    projectList = p
                });
        }
    }
}
