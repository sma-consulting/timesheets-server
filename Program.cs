using Azure.Identity;
using Azure.Storage.Blobs;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using sma.plan;

// The isolated worker's entry point: builds the host that runs the functions
// in their own process. ASP.NET Core integration keeps HttpRequest and
// IActionResult working as they did in-process.
var host = new HostBuilder()
	.ConfigureFunctionsWebApplication(worker =>
	{
		// When it's on, database logging wraps everything, so even the checks'
		// own reads are logged with the call (see DbLog).
		if (DbLog.Enabled)
		{
			worker.UseMiddleware<DbLogMiddleware>();
		}

		// In this order: hand each call's HTTP request to SecurityService,
		// then refuse it unless the function's [Allow] role is met.
		worker.UseMiddleware<RequestContextMiddleware>();
		worker.UseMiddleware<SecurityMiddleware>();
	})
	.ConfigureServices(services =>
	{
		// Responses serialized with Newtonsoft, as in-process, so the
		// frontend sees exactly the same JSON.
		services.AddMvc().AddNewtonsoftJson();

		services.AddScoped<RequestContext>();

		// repo definitions
		services.AddSingleton<IProjectRepo, ProjectRepo>();
		services.AddSingleton<ITeamMemberRepo, TeamMemberRepo>();
		services.AddSingleton<IUserRepo, UserRepo>();
		services.AddSingleton<ICurveDistributionRepo, CurveDistributionRepo>();
		services.AddSingleton<IRangeDistributionRepo, RangeDistributionRepo>();
		services.AddSingleton<ITimeEntryRepo, TimeEntryRepo>();
		services.AddSingleton<IProjectTaskRepo, ProjectTaskRepo>();
		services.AddSingleton<IProjectSubTaskRepo, ProjectSubTaskRepo>();
		services.AddSingleton<IProjectAssignmentRepo, ProjectAssignmentRepo>();
		services.AddSingleton<ICustomerRepo, CustomerRepo>();
		services.AddSingleton<IProjectBillingRateRepo, ProjectBillingRateRepo>();
		services.AddSingleton<IExpenseRepo, ExpenseRepo>();
		services.AddSingleton<IExpenseReceiptRepo, ExpenseReceiptRepo>();
		services.AddSingleton<IInvoiceRepo, InvoiceRepo>();
		services.AddSingleton<IProjectFinancialsRepo, ProjectFinancialsRepo>();
		services.AddSingleton<IReimbursementBatchRepo, ReimbursementBatchRepo>();
		services.AddSingleton<IHolidayRepo, HolidayRepo>();
		services.AddSingleton<IProjectRoleRepo, ProjectRoleRepo>();
		services.AddSingleton<IMonthReviewRepo, MonthReviewRepo>();
		services.AddSingleton<IPendingReviewRepo, PendingReviewRepo>();
		services.AddSingleton<IPdfTemplateRepo, PdfTemplateRepo>();
		services.AddSingleton<IInvoicePackageRepo, InvoicePackageRepo>();

		// Receipt files (see StorageService below).
		services.AddSingleton(sp =>
		{
			string container = Environment.GetEnvironmentVariable("RECEIPT_CONTAINER_NAME") ?? "expense-receipts";

			BlobContainerClient client = StorageService().GetBlobContainerClient(container);
			client.CreateIfNotExists(); // private by default
			return client;
		});

		// Database logs, in their own container of the same storage account.
		if (DbLog.Enabled)
		{
			services.AddHostedService(sp => new DbLogWriter(
				() => StorageService().GetBlobContainerClient(
					Environment.GetEnvironmentVariable("DB_LOG_CONTAINER") ?? "db-logs"),
				sp.GetRequiredService<ILogger<DbLogWriter>>()));
		}

		// service definitions
		// Scoped, not transient: one per request, shared by the middleware and
		// every service, so the caller is looked up once rather than per check.
		services.AddScoped<ISecurityService, SecurityService>();
		services.AddScoped<IUserService, UserService>();
		services.AddScoped<IConfigurationService, ConfigurationService>();
		services.AddScoped<ITeamMemberService, TeamMemberService>();
		services.AddScoped<IProjectService, ProjectService>();
		services.AddScoped<ITimeEntryService, TimeEntryService>();
		services.AddScoped<IProjectTaskService, ProjectTaskService>();
		services.AddScoped<IProjectSubTaskService, ProjectSubTaskService>();
		services.AddScoped<IProjectAssignmentService, ProjectAssignmentService>();
		services.AddScoped<IPricingService, PricingService>();
		services.AddScoped<IInvoiceDraftService, InvoiceDraftService>();
	})
	.Build();

// A function without [Allow] is refused on every call; say so at startup
// rather than leaving it to be found from a failed request.
var missing = SecurityMiddleware.FunctionsWithoutAllow().ToList();
if (missing.Count > 0)
{
	host.Services.GetRequiredService<ILoggerFactory>()
		.CreateLogger("Security")
		.LogWarning("These functions have no [Allow] role and will refuse every call: {Functions}",
			string.Join(", ", missing));
}

// Indexes for the fields queries filter by (see DatabaseIndexes). In the
// background, so startup isn't held up; until they exist the queries still
// work, just slower.
_ = Task.Run(() =>
{
	ILogger logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DatabaseIndexes");
	DatabaseIndexes.Ensure((index, ex) =>
		logger.LogWarning(ex, "Couldn't create the index on {Index}.", index));
});

// The paid hours off project and its tasks (see PaidTimeOffSeed). In the
// background, so startup isn't held up; it adds only what's missing.
_ = Task.Run(() =>
{
	try
	{
		PaidTimeOffSeed.Run(
			host.Services.GetRequiredService<IProjectRepo>(),
			host.Services.GetRequiredService<IProjectTaskRepo>(),
			host.Services.GetRequiredService<IProjectSubTaskRepo>());
	}
	catch (Exception ex)
	{
		host.Services.GetRequiredService<ILoggerFactory>()
			.CreateLogger("PaidTimeOffSeed")
			.LogWarning(ex, "Couldn't set up the paid hours off project.");
	}
});

// The holidays a new database starts with (see HolidaySeed). In the background,
// so startup isn't held up; it does nothing once there are holidays.
_ = Task.Run(() =>
{
	try
	{
		HolidaySeed.Run(host.Services.GetRequiredService<IHolidayRepo>());
	}
	catch (Exception ex)
	{
		host.Services.GetRequiredService<ILoggerFactory>()
			.CreateLogger("HolidaySeed")
			.LogWarning(ex, "Couldn't add the starting holidays.");
	}
});

host.Run();

// The storage account for receipts and database logs. Locally a connection
// string (Azurite) or the storage URL with your own Azure login; in Azure the
// account URL plus the Function App's managed identity, so no key is stored
// anywhere.
static BlobServiceClient StorageService()
{
	string connection = Environment.GetEnvironmentVariable("RECEIPT_STORAGE_CONNECTION");
	string url = Environment.GetEnvironmentVariable("RECEIPT_STORAGE_URL");

	if (!string.IsNullOrWhiteSpace(connection))
	{
		return new BlobServiceClient(connection);
	}
	if (!string.IsNullOrWhiteSpace(url))
	{
		return new BlobServiceClient(new Uri(url), new DefaultAzureCredential());
	}
	throw new InvalidOperationException(
		"Set RECEIPT_STORAGE_CONNECTION or RECEIPT_STORAGE_URL so receipts can be stored.");
}
