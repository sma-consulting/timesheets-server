using System.Collections.Generic;

namespace sma.plan
{
	// What time is worth, in decimal: the one place the server prices hours.
	// See PricingService.
	internal interface IPricingService
	{
		// Everything pricing a project's time needs - its rates and which of
		// its sub-tasks are billable - loaded once, for pricing many entries.
		ProjectPricing ForProject(Project project);

		// The same for many projects at once, by project id - two reads in all.
		Dictionary<string, ProjectPricing> ForProjects(List<Project> projects);
	}
}
