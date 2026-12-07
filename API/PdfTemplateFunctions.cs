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
	// PDF layouts made with the pdfme Designer (PdfTemplate), each with its
	// own id, name and type. Anyone signed in reads them - project managers
	// make invoice PDFs too, and a layout holds no data - but only admins
	// create, change, delete or pick the default.
	internal class PdfTemplateFunctions : RequestHandler
	{
		private readonly IPdfTemplateRepo _templateRepo;
		private readonly IProjectRepo _projectRepo;
		private readonly IUserRepo _userRepo;
		private readonly ISecurityService _securityService;

		public PdfTemplateFunctions(
			IPdfTemplateRepo templateRepo,
			IProjectRepo projectRepo,
			IUserRepo userRepo,
			ISecurityService securityService)
		{
			_templateRepo = templateRepo;
			_projectRepo = projectRepo;
			_userRepo = userRepo;
			_securityService = securityService;
		}

		// A type's templates (?type=invoice) by name, without their JSON: for
		// choosing one. Each says how many projects use it.
		[Allow(Role.SignedIn)]
		[Function("GetPdfTemplates")]
		public async Task<IActionResult> RunGetPdfTemplates(
			[HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "pdfTemplate/")] HttpRequest req)
		{
			string type = QueryValue(req, "type");
			if (!PdfTemplate.Types.Contains(type))
			{
				return Invalid(Errors.PdfTemplates.TypeInvalid);
			}

			return Ok(
				() =>
				{
					// Projects choose invoice templates; other types aren't chosen yet.
					Dictionary<string, int> use = type == PdfTemplate.TypeInvoice
						? _projectRepo.GetInvoiceTemplateUse()
							.GroupBy(p => p.InvoiceTemplateId)
							.ToDictionary(g => g.Key, g => g.Count())
						: new Dictionary<string, int>();
					Dictionary<string, string> names = new();
					return _templateRepo.GetByType(type)
						.Select(t => Describe(t, use.GetValueOrDefault(t.Id), names))
						.ToList();
				},
				(list) => new
				{
					pdfTemplateList = list
				});
		}

		// One template, with its JSON.
		[Allow(Role.SignedIn)]
		[Function("GetPdfTemplate")]
		public async Task<IActionResult> RunGetPdfTemplate(
			[HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "pdfTemplate/{id}/")] HttpRequest req,
			string id)
		{
			PdfTemplate template = _templateRepo.Find(id);
			if (template == null)
			{
				return Invalid(Errors.PdfTemplates.NotFound);
			}

			return Ok(
				() => template,
				(t) => new
				{
					pdfTemplate = Describe((PdfTemplate)t)
				});
		}

		// A new template: { name, type, template }, pdfme's template with its
		// basePdf and schemas.
		[Allow(Role.Admin)]
		[Function("CreatePdfTemplate")]
		public async Task<IActionResult> RunCreatePdfTemplate(
			[HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "pdfTemplate/")] HttpRequest req)
		{
			JObject body = await ReadBody(req);
			string type = body?["type"]?.Type == JTokenType.String ? (string)body["type"] : null;
			if (!PdfTemplate.Types.Contains(type))
			{
				return Invalid(Errors.PdfTemplates.TypeInvalid);
			}
			string json = TemplateJson(body?["template"]);
			if (json == null)
			{
				return Invalid(Errors.PdfTemplates.TemplateInvalid);
			}
			PdfTemplate template = new()
			{
				Type = type,
				TemplateJson = json,
				IsDefault = false,
			};
			ApiError invalid = SetName(template, body["name"]);
			if (invalid != null)
			{
				return Invalid(invalid);
			}
			Stamp(template);

			return Ok(
				() => _templateRepo.Create(template),
				(t) => new
				{
					pdfTemplate = Describe((PdfTemplate)t)
				});
		}

		// Changes a template: { name?, template? }. What's left out stays as
		// stored, so a rename sends only the name.
		[Allow(Role.Admin)]
		[Function("UpdatePdfTemplate")]
		public async Task<IActionResult> RunUpdatePdfTemplate(
			[HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "pdfTemplate/{id}/update/")] HttpRequest req,
			string id)
		{
			PdfTemplate template = _templateRepo.Find(id);
			if (template == null)
			{
				return Invalid(Errors.PdfTemplates.NotFound);
			}
			JObject body = await ReadBody(req);
			if (body == null)
			{
				return Invalid(Errors.PdfTemplates.TemplateInvalid);
			}
			if (body["name"] != null)
			{
				ApiError invalid = SetName(template, body["name"]);
				if (invalid != null)
				{
					return Invalid(invalid);
				}
			}
			if (body["template"] != null)
			{
				string json = TemplateJson(body["template"]);
				if (json == null)
				{
					return Invalid(Errors.PdfTemplates.TemplateInvalid);
				}
				template.TemplateJson = json;
			}
			Stamp(template);

			return Ok(
				() => _templateRepo.Update(template).Item2,
				(t) => new
				{
					pdfTemplate = Describe((PdfTemplate)t)
				});
		}

		// Deletes a template. Projects that used it go back to the default.
		[Allow(Role.Admin)]
		[Function("DeletePdfTemplate")]
		public async Task<IActionResult> RunDeletePdfTemplate(
			[HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = "pdfTemplate/{id}/")] HttpRequest req,
			string id)
		{
			PdfTemplate template = _templateRepo.Find(id);
			if (template == null)
			{
				return Invalid(Errors.PdfTemplates.NotFound);
			}

			return Ok(
				() =>
				{
					long projects = template.Type == PdfTemplate.TypeInvoice
						? _projectRepo.ClearInvoiceTemplate(id)
						: 0;
					_templateRepo.Delete(id);
					return new { deletedPdfTemplate = id, projectsReset = projects };
				},
				(r) => r);
		}

		// Makes the template its type's default.
		[Allow(Role.Admin)]
		[Function("SetDefaultPdfTemplate")]
		public async Task<IActionResult> RunSetDefaultPdfTemplate(
			[HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "pdfTemplate/{id}/setDefault/")] HttpRequest req,
			string id)
		{
			PdfTemplate template = _templateRepo.Find(id);
			if (template == null)
			{
				return Invalid(Errors.PdfTemplates.NotFound);
			}

			return Ok(
				() =>
				{
					_templateRepo.SetDefault(id, template.Type);
					return _templateRepo.Find(id);
				},
				(t) => new
				{
					pdfTemplate = Describe((PdfTemplate)t)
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

		// The pdfme template as text, or null when it isn't one: an object with
		// a basePdf and a list of schemas.
		private static string TemplateJson(JToken token)
		{
			return token is JObject template && template["basePdf"] != null && template["schemas"] is JArray
				? template.ToString(Formatting.None)
				: null;
		}

		// Sets the template's name from `value`, trimmed. Null when it's fine,
		// otherwise why not.
		private ApiError SetName(PdfTemplate template, JToken value)
		{
			string name = value?.Type == JTokenType.String ? ((string)value).Trim() : null;
			if (string.IsNullOrEmpty(name))
			{
				return Errors.PdfTemplates.NameRequired;
			}
			if (name.Length > PdfTemplate.MaxNameLength)
			{
				return Errors.PdfTemplates.NameTooLong;
			}
			if (_templateRepo.NameTaken(template.Type, name, template.Id))
			{
				return Errors.PdfTemplates.NameTaken(name);
			}
			template.Name = name;
			return null;
		}

		private void Stamp(PdfTemplate template)
		{
			template.UpdatedAt = DateTime.UtcNow;
			template.UpdatedBy = _securityService.GetCurrentUserId();
		}

		// A template as the page gets it: pdfme's JSON as an object (when it was
		// read), who saved it last by name, and - in lists - how many projects
		// use it. `names` saves looking the same person up twice in a list.
		private object Describe(PdfTemplate template, int? projectCount = null, Dictionary<string, string> names = null)
		{
			names ??= new Dictionary<string, string>();
			string updatedBy = template.UpdatedBy ?? "";
			if (!names.TryGetValue(updatedBy, out string updatedByName))
			{
				updatedByName = UserName(template.UpdatedBy);
				names[updatedBy] = updatedByName;
			}
			return new
			{
				id = template.Id,
				name = template.Name,
				type = template.Type,
				isDefault = template.IsDefault,
				template = template.TemplateJson == null ? null : JToken.Parse(template.TemplateJson),
				updatedAt = template.UpdatedAt,
				updatedBy = template.UpdatedBy,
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
