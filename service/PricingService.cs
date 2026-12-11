using System;
using System.Collections.Generic;
using System.Linq;

namespace sma.plan
{
	// What an hour is worth - the server's one rule for it, in decimal. Every
	// endpoint that needs time in dollars prices it here, so they can't
	// disagree. It's the same rule as the frontend's priceEntry
	// (model/InvoiceBuilder.js), which invoices and the reports still use
	// until they move here:
	//  - time on a non-billable project, or on a non-billable sub-task, isn't
	//    billed;
	//  - otherwise it's billed at its person's rate on the project's rate list
	//    that day - hours × rate, to the cent, halves rounded up;
	//  - billable time with no rate that day isn't valued, but counted as
	//    unpriced rather than dropped, so it can be pointed out.
	internal class PricingService : IPricingService
	{
		private readonly IProjectSubTaskRepo _subTaskRepo;
		private readonly IProjectBillingRateRepo _rateRepo;

		public PricingService(IProjectSubTaskRepo subTaskRepo, IProjectBillingRateRepo rateRepo)
		{
			_subTaskRepo = subTaskRepo;
			_rateRepo = rateRepo;
		}

		public ProjectPricing ForProject(Project project)
		{
			HashSet<string> nonBillable = _subTaskRepo
				.GetInProjects(new[] { project.Id }, Array.Empty<string>())
				.Where(s => !s.Billable)
				.Select(s => s.Id)
				.ToHashSet();
			List<ProjectBillingRate> rates = _rateRepo.GetForProjects(new[] { project });
			return new ProjectPricing(project.ProjectType != Project.TypeNonBillable, nonBillable, rates);
		}

		// The same for many projects at once, by project id: their sub-tasks in
		// one read and their rates in another, however many there are.
		public Dictionary<string, ProjectPricing> ForProjects(List<Project> projects)
		{
			List<string> ids = projects.Select(p => p.Id).ToList();
			ILookup<string, string> nonBillable = _subTaskRepo
				.GetInProjects(ids, Array.Empty<string>())
				.Where(s => !s.Billable)
				.ToLookup(s => s.ProjectId, s => s.Id);
			ILookup<string, ProjectBillingRate> rates = _rateRepo.GetForProjects(projects)
				.ToLookup(r => r.ProjectId);
			return projects.ToDictionary(
				p => p.Id,
				p => new ProjectPricing(p.ProjectType != Project.TypeNonBillable, nonBillable[p.Id].ToHashSet(), rates[p.Id]));
		}
	}

	internal enum PriceStatus
	{
		Billed,
		// The project or the sub-task isn't billable.
		NonBillable,
		// Billable, but its person has no rate on the project's list that day.
		NoRate,
	}

	internal readonly struct PricedEntry
	{
		public PricedEntry(decimal hours, PriceStatus status, decimal? rate, decimal amount)
		{
			Hours = hours;
			Status = status;
			Rate = rate;
			Amount = amount;
		}

		public decimal Hours { get; }
		public PriceStatus Status { get; }
		public decimal? Rate { get; }
		public decimal Amount { get; }
	}

	// One project's pricing, ready to price its entries: its rates, by person,
	// and its non-billable sub-tasks.
	internal class ProjectPricing
	{
		private readonly bool _billableProject;
		private readonly HashSet<string> _nonBillableSubTasks;
		private readonly Dictionary<string, List<ProjectBillingRate>> _ratesByPerson;

		public ProjectPricing(bool billableProject, HashSet<string> nonBillableSubTasks, IEnumerable<ProjectBillingRate> rates)
		{
			_billableProject = billableProject;
			_nonBillableSubTasks = nonBillableSubTasks ?? new HashSet<string>();
			_ratesByPerson = (rates ?? Enumerable.Empty<ProjectBillingRate>())
				.Where(r => r.TeamMemberId != null)
				.GroupBy(r => r.TeamMemberId)
				.ToDictionary(g => g.Key, g => g.ToList());
		}

		// Whether time on the sub-task is billable at all - rate or not.
		public bool IsBillable(string projectSubTaskId)
		{
			return _billableProject && !_nonBillableSubTasks.Contains(projectSubTaskId ?? "");
		}

		// Whether the entry is billed: its PM's say if they gave one
		// (BillableOverride), else its sub-task's. Never on a non-billable
		// project.
		public bool IsBillable(TimeEntry entry)
		{
			return _billableProject
				&& (entry.BillableOverride ?? !_nonBillableSubTasks.Contains(entry.ProjectSubTaskId ?? ""));
		}

		public PricedEntry Price(TimeEntry entry)
		{
			decimal hours = entry.Hours;
			if (!IsBillable(entry))
			{
				return new PricedEntry(hours, PriceStatus.NonBillable, null, 0m);
			}

			ProjectBillingRate rate = null;
			if (entry.TeamMemberId != null && _ratesByPerson.TryGetValue(entry.TeamMemberId, out var theirs))
			{
				rate = theirs.FirstOrDefault(r => r.StartDate <= entry.Date && (r.EndDate == null || r.EndDate >= entry.Date));
			}
			if (rate == null)
			{
				return new PricedEntry(hours, PriceStatus.NoRate, null, 0m);
			}

			decimal amount = Math.Round(hours * rate.HourlyRate, 2, MidpointRounding.AwayFromZero);
			return new PricedEntry(hours, PriceStatus.Billed, rate.HourlyRate, amount);
		}
	}

	// Priced time added up: all of it, the billable part (priced or not), what
	// the priced part is worth, and the billable hours with no rate.
	internal class PricedTotal
	{
		public decimal Hours { get; private set; }
		public decimal BillableHours { get; private set; }
		public decimal Amount { get; private set; }
		public decimal UnpricedHours { get; private set; }

		public void Add(PricedEntry priced)
		{
			Hours += priced.Hours;
			if (priced.Status == PriceStatus.NonBillable)
			{
				return;
			}
			BillableHours += priced.Hours;
			Amount += priced.Amount;
			if (priced.Status == PriceStatus.NoRate)
			{
				UnpricedHours += priced.Hours;
			}
		}
	}
}
