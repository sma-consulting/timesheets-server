using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace sma.plan
{
	// Invoice packages (InvoicePackage): the sections of a project's invoice
	// PDF and the template each uses. Anyone signed in reads them - project
	// managers make invoice PDFs and pick a project's package - but only
	// admins create, change, delete or pick the default.
	internal class InvoicePackageFunctions : RequestHandler
	{
		private readonly IInvoicePackageRepo _packageRepo;
		private readonly IPdfTemplateRepo _templateRepo;
		private readonly IProjectRepo _projectRepo;
		private readonly IUserRepo _userRepo;
		private readonly ISecurityService _securityService;

		public InvoicePackageFunctions(
			IInvoicePackageRepo packageRepo,
			IPdfTemplateRepo templateRepo,
			IProjectRepo projectRepo,
			IUserRepo userRepo,
			ISecurityService securityService)
		{
			_packageRepo = packageRepo;
			_templateRepo = templateRepo;
			_projectRepo = projectRepo;
			_userRepo = userRepo;
			_securityService = securityService;
		}

		// Every package by name, with its sections (they're small) and how
		// many projects use it.
		[Allow(Role.SignedIn)]
		[Function("GetInvoicePackages")]
		public async Task<IActionResult> RunGetInvoicePackages(
			[HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "invoicePackage/")] HttpRequest req)
		{
			return Ok(
				() =>
				{
					Dictionary<string, int> use = _projectRepo.GetInvoicePackageUse()
						.GroupBy(p => p.InvoicePackageId)
						.ToDictionary(g => g.Key, g => g.Count());
					Dictionary<string, string> names = new();
					return _packageRepo.GetByName()
						.Select(p => Describe(p, use.GetValueOrDefault(p.Id), names))
						.ToList();
				},
				(list) => new
				{
					invoicePackageList = list
				});
		}

		// One package.
		[Allow(Role.SignedIn)]
		[Function("GetInvoicePackage")]
		public async Task<IActionResult> RunGetInvoicePackage(
			[HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "invoicePackage/{id}/")] HttpRequest req,
			string id)
		{
			InvoicePackage package = _packageRepo.Find(id);
			if (package == null)
			{
				return Invalid(Errors.InvoicePackages.NotFound);
			}

			return Ok(
				() => package,
				(p) => new
				{
					invoicePackage = Describe((InvoicePackage)p)
				});
		}

		// A new package: { name, sections }. Without sections it has the $ info
		// section alone.
		[Allow(Role.Admin)]
		[Function("CreateInvoicePackage")]
		public async Task<IActionResult> RunCreateInvoicePackage(
			[HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "invoicePackage/")] HttpRequest req)
		{
			JObject body = await ReadBody(req);
			if (body == null)
			{
				return Invalid(Errors.InvoicePackages.SectionsInvalid);
			}
			InvoicePackage package = new()
			{
				IsDefault = false,
				Sections = new()
				{
					new() { Kind = InvoicePackageSection.KindInfo, Included = true, TemplateId = null },
				},
			};
			ApiError invalid = SetName(package, body["name"])
				?? (body["sections"] != null ? SetSections(package, body["sections"]) : null);
			if (invalid != null)
			{
				return Invalid(invalid);
			}
			Stamp(package);

			return Ok(
				() => _packageRepo.Create(package),
				(p) => new
				{
					invoicePackage = Describe((InvoicePackage)p)
				});
		}

		// Changes a package: { name?, sections? }. What's left out stays as
		// stored, so a rename sends only the name.
		[Allow(Role.Admin)]
		[Function("UpdateInvoicePackage")]
		public async Task<IActionResult> RunUpdateInvoicePackage(
			[HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "invoicePackage/{id}/update/")] HttpRequest req,
			string id)
		{
			InvoicePackage package = _packageRepo.Find(id);
			if (package == null)
			{
				return Invalid(Errors.InvoicePackages.NotFound);
			}
			JObject body = await ReadBody(req);
			if (body == null)
			{
				return Invalid(Errors.InvoicePackages.SectionsInvalid);
			}
			ApiError invalid = (body["name"] != null ? SetName(package, body["name"]) : null)
				?? (body["sections"] != null ? SetSections(package, body["sections"]) : null);
			if (invalid != null)
			{
				return Invalid(invalid);
			}
			Stamp(package);

			return Ok(
				() => _packageRepo.Update(package).Item2,
				(p) => new
				{
					invoicePackage = Describe((InvoicePackage)p)
				});
		}

		// Deletes a package. Projects that used it go back to the default.
		[Allow(Role.Admin)]
		[Function("DeleteInvoicePackage")]
		public async Task<IActionResult> RunDeleteInvoicePackage(
			[HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = "invoicePackage/{id}/")] HttpRequest req,
			string id)
		{
			InvoicePackage package = _packageRepo.Find(id);
			if (package == null)
			{
				return Invalid(Errors.InvoicePackages.NotFound);
			}

			return Ok(
				() =>
				{
					long projects = _projectRepo.ClearInvoicePackage(id);
					_packageRepo.Delete(id);
					return new { deletedInvoicePackage = id, projectsReset = projects };
				},
				(r) => r);
		}

		// Makes the package the default.
		[Allow(Role.Admin)]
		[Function("SetDefaultInvoicePackage")]
		public async Task<IActionResult> RunSetDefaultInvoicePackage(
			[HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "invoicePackage/{id}/setDefault/")] HttpRequest req,
			string id)
		{
			InvoicePackage package = _packageRepo.Find(id);
			if (package == null)
			{
				return Invalid(Errors.InvoicePackages.NotFound);
			}

			return Ok(
				() =>
				{
					_packageRepo.SetDefault(id);
					return _packageRepo.Find(id);
				},
				(p) => new
				{
					invoicePackage = Describe((InvoicePackage)p)
				});
		}

		// The body as JSON, or null when it isn't.
		private static async Task<JObject> ReadBody(HttpRequest req)
		{
			try
			{
				return JObject.Parse(await new StreamReader(req.Body).ReadToEndAsync());
			}
			catch (JsonException)
			{
				return null;
			}
		}

		// Sets the package's name from `value`, trimmed. Null when it's fine,
		// otherwise why not.
		private ApiError SetName(InvoicePackage package, JToken value)
		{
			string name = value?.Type == JTokenType.String ? ((string)value).Trim() : null;
			if (string.IsNullOrEmpty(name))
			{
				return Errors.InvoicePackages.NameRequired;
			}
			if (name.Length > InvoicePackage.MaxNameLength)
			{
				return Errors.InvoicePackages.NameTooLong;
			}
			if (_packageRepo.NameTaken(name, package.Id))
			{
				return Errors.InvoicePackages.NameTaken(name);
			}
			package.Name = name;
			return null;
		}

		// Sets the package's sections from `value`: a list of { kind, included,
		// templateId }, in PDF order. Each kind at most once; the $ info section
		// is always there and included. A template must exist and be of the
		// type its kind is laid out with; a kind without templates yet has
		// none. Null when it's fine, otherwise why not.
		private ApiError SetSections(InvoicePackage package, JToken value)
		{
			if (value is not JArray list)
			{
				return Errors.InvoicePackages.SectionsInvalid;
			}
			List<InvoicePackageSection> sections = new();
			foreach (JToken item in list)
			{
				string kind = item["kind"]?.Type == JTokenType.String ? (string)item["kind"] : null;
				JToken included = item["included"];
				JToken templateToken = item["templateId"];
				if (!InvoicePackageSection.Kinds.Contains(kind) ||
					sections.Any(s => s.Kind == kind) ||
					included?.Type != JTokenType.Boolean ||
					(templateToken != null && templateToken.Type != JTokenType.Null && templateToken.Type != JTokenType.String))
				{
					return Errors.InvoicePackages.SectionsInvalid;
				}
				string templateId = templateToken?.Type == JTokenType.String ? ((string)templateToken).Trim() : null;
				templateId = string.IsNullOrEmpty(templateId) ? null : templateId;
				if (templateId != null)
				{
					if (!InvoicePackageSection.TemplateTypes.TryGetValue(kind, out string type))
					{
						return Errors.InvoicePackages.SectionsInvalid;
					}
					if (_templateRepo.Find(templateId)?.Type != type)
					{
						return Errors.InvoicePackages.TemplateNotFound;
					}
				}
				sections.Add(new InvoicePackageSection
				{
					Kind = kind,
					Included = (bool)included,
					TemplateId = templateId,
				});
			}
			if (!sections.Any(s => s.Kind == InvoicePackageSection.KindInfo && s.Included))
			{
				return Errors.InvoicePackages.SectionsInvalid;
			}
			package.Sections = sections;
			return null;
		}

		private void Stamp(InvoicePackage package)
		{
			package.UpdatedAt = DateTime.UtcNow;
			package.UpdatedBy = _securityService.GetCurrentUserId();
		}

		// A package as the page gets it: its sections, who saved it last by
		// name, and - in lists - how many projects use it. `names` saves
		// looking the same person up twice in a list.
		private object Describe(InvoicePackage package, int? projectCount = null, Dictionary<string, string> names = null)
		{
			names ??= new Dictionary<string, string>();
			string updatedBy = package.UpdatedBy ?? "";
			if (!names.TryGetValue(updatedBy, out string updatedByName))
			{
				updatedByName = UserName(package.UpdatedBy);
				names[updatedBy] = updatedByName;
			}
			return new
			{
				id = package.Id,
				name = package.Name,
				isDefault = package.IsDefault,
				sections = (package.Sections ?? new()).Select(s => new
				{
					kind = s.Kind,
					included = s.Included,
					templateId = s.TemplateId,
				}),
				updatedAt = package.UpdatedAt,
				updatedBy = package.UpdatedBy,
				updatedByName,
				projectCount,
			};
		}

		// A user's display name, or their email; null if they no longer exist.
		private string UserName(string userId)
		{
			if (string.IsNullOrWhiteSpace(userId))
			{
				return null;
			}
			try
			{
				User user = _userRepo.Get(userId);
				return string.IsNullOrWhiteSpace(user.DisplayName) ? user.Email : user.DisplayName;
			}
			catch (InvalidOperationException)
			{
				return null;
			}
		}
	}
}
