using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace sma.plan
{
	// PDF layouts made with the pdfme Designer, by name ("invoice"). Anyone
	// signed in reads them - project managers make invoice PDFs too, and a
	// layout holds no data - but only admins save or remove one. Removing it
	// puts the page's built-in layout back.
	internal class PdfTemplateFunctions : RequestHandler
	{
		// Lower-case letters, digits and dashes: "invoice", "summary-invoice".
		private static readonly Regex ValidName = new("^[a-z0-9-]{1,40}$");

		private readonly IPdfTemplateRepo _templateRepo;
		private readonly IUserRepo _userRepo;
		private readonly ISecurityService _securityService;

		public PdfTemplateFunctions(
			IPdfTemplateRepo templateRepo,
			IUserRepo userRepo,
			ISecurityService securityService)
		{
			_templateRepo = templateRepo;
			_userRepo = userRepo;
			_securityService = securityService;
		}

		// The saved template, or null when there's none and the built-in layout
		// applies.
		[Allow(Role.SignedIn)]
		[Function("GetPdfTemplate")]
		public async Task<IActionResult> RunGetPdfTemplate(
			[HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "pdfTemplate/{name}/")] HttpRequest req,
			string name)
		{
			if (!ValidName.IsMatch(name ?? ""))
			{
				return Invalid(Errors.PdfTemplates.NameInvalid);
			}

			return Ok(
				() => _templateRepo.GetByName(name),
				(t) => new
				{
					pdfTemplate = Describe((PdfTemplate)t)
				});
		}

		// Creates or replaces the template. The body is { template: {...} },
		// pdfme's template with its basePdf and schemas.
		[Allow(Role.Admin)]
		[Function("SavePdfTemplate")]
		public async Task<IActionResult> RunSavePdfTemplate(
			[HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "pdfTemplate/{name}/")] HttpRequest req,
			string name)
		{
			if (!ValidName.IsMatch(name ?? ""))
			{
				return Invalid(Errors.PdfTemplates.NameInvalid);
			}

			JObject template;
			try
			{
				JObject body = JObject.Parse(await new StreamReader(req.Body).ReadToEndAsync());
				template = body["template"] as JObject;
			}
			catch (JsonException)
			{
				template = null;
			}
			if (template == null || template["basePdf"] == null || template["schemas"] is not JArray)
			{
				return Invalid(Errors.PdfTemplates.TemplateInvalid);
			}

			PdfTemplate saved = new()
			{
				Name = name,
				TemplateJson = template.ToString(Formatting.None),
				UpdatedAt = DateTime.UtcNow,
				UpdatedBy = _securityService.GetCurrentUserId(),
			};

			return Ok(
				() => _templateRepo.Save(saved),
				(t) => new
				{
					pdfTemplate = Describe((PdfTemplate)t)
				});
		}

		// Removes the template, so the built-in layout applies again. Nothing to
		// remove is fine: the layout is already the built-in one.
		[Allow(Role.Admin)]
		[Function("DeletePdfTemplate")]
		public async Task<IActionResult> RunDeletePdfTemplate(
			[HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = "pdfTemplate/{name}/")] HttpRequest req,
			string name)
		{
			if (!ValidName.IsMatch(name ?? ""))
			{
				return Invalid(Errors.PdfTemplates.NameInvalid);
			}

			return Ok(
				() =>
				{
					_templateRepo.DeleteByName(name);
					return name;
				},
				(n) => new
				{
					deletedPdfTemplate = n
				});
		}

		// The template as the page gets it: pdfme's JSON as an object, and who
		// saved it last, by name.
		private object Describe(PdfTemplate template)
		{
			if (template == null)
			{
				return null;
			}
			return new
			{
				name = template.Name,
				template = JToken.Parse(template.TemplateJson),
				updatedAt = template.UpdatedAt,
				updatedBy = template.UpdatedBy,
				updatedByName = UserName(template.UpdatedBy),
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
