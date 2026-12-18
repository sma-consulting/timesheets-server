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
    internal class LoginRequest
    {
        public string Email { get; set; }
    }

    internal class UserFunctions : RequestHandler
    {

        private ISecurityService _securityService;
        private IUserService _userService;
        private ILogger<UserFunctions> _logger;


		public UserFunctions(ISecurityService securityService, IUserService userService, ILogger<UserFunctions> logger) 
        { 
            _securityService = securityService;
            _userService = userService;
            _logger = logger;
        }

		private static IActionResult NotSignedIn()
		{
			return new OkObjectResult(Envelope(401, Errors.Auth.NotSignedIn));
		}

		[Allow(Role.Anyone)]
		[Function("WhoAmI")]
		public async Task<IActionResult> RunWhoAmI(
		[HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "whoami")] HttpRequest req)
		{
			var email = _securityService.GetCurrentEmail();

			if (string.IsNullOrWhiteSpace(email))
			{
				return NotSignedIn();
			}

			// The sandbox's "Testing as" switch: whether the app shows it, and the
			// role picked, which the admin flag then follows.
			string testRole = _securityService.TestRole();

			return Ok(
				() => _userService.ResolveOrCreate(email),
				(t) => new
				{
					teamMember = t,
					isAdmin = testRole != null ? _securityService.IsCurrentUserAdmin() : _userService.IsAdmin(email),
					isProjectManager = IsProjectManager(email, testRole),
					roleSwitch = _securityService.RoleSwitchEnabled(),
					testRole,
					// Whether the app offers to load test data, and into which database.
					devSeed = DevSeed.Enabled(),
					devSeedDatabase = DevSeed.Enabled() ? DevSeed.DatabaseName() : null,
				});
		}


		[Allow(Role.Anyone)]
		[Function("Login")]
		public async Task<IActionResult> RunLogin(
		[HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "login")] HttpRequest req)
		{
			LoginRequest login = JsonConvert.DeserializeObject<LoginRequest>(
				await new StreamReader(req.Body).ReadToEndAsync());

			if (string.IsNullOrWhiteSpace(login?.Email))
			{
				return NotSignedIn();
			}

			// As in WhoAmI: the admin flag follows a "Testing as" role, so the
			// page and the server agree after switching user in the dev login box.
			string testRole = _securityService.TestRole();

			return Ok(
				() => _userService.ResolveOrCreate(login.Email),
				(t) => new
				{
					teamMember = t,
					isAdmin = testRole != null ? testRole == SandboxRoles.Admin : _userService.IsAdmin(login.Email),
					isProjectManager = IsProjectManager(login.Email, testRole),
					roleSwitch = _securityService.RoleSwitchEnabled(),
					testRole,
					devSeed = DevSeed.Enabled(),
					devSeedDatabase = DevSeed.Enabled() ? DevSeed.DatabaseName() : null,
				});
		}

		// The "pm" privilege, which only keeps Projects and Reviews in the menu.
		// Testing as "PM" on the sandbox has it; testing as anything else doesn't.
		private bool IsProjectManager(string email, string testRole)
		{
			return testRole != null ? testRole == SandboxRoles.ProjectManager : _userService.IsProjectManager(email);
		}

		// Admin-only: User carries IsAdmin, so this is the privilege table - anyone
		// able to write it could make themselves an administrator.
		[Allow(Role.Admin)]
		[Function("CreateUser")]
        public async Task<IActionResult> RunCreateUser(
            [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "user/create/")] HttpRequest req)
        {
            User user = JsonConvert.DeserializeObject<User>(
                await new StreamReader(req.Body).ReadToEndAsync());

            return Ok(
                () => (new DatabaseRepo<User>()).Create(user),
                (p) => new
                {
                    user = p
                });
        }


        [Allow(Role.Admin)]
        [Function("DeleteUser")]
        public async Task<IActionResult> RunDeleteUser(
            [HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = "user/{id}/")] HttpRequest req, string id)
        {
            return Ok(
                () => (new DatabaseRepo<User>()).Delete(id),
                (p) => new
                {
                    deletedUser = p
                });
        }


        [Allow(Role.Admin)]
        [Function("GetUser")]
        public async Task<IActionResult> RunGetUser(
            [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "user/{id}/")] HttpRequest req, string id)
        {
            return Ok(
                () => (new DatabaseRepo<User>()).Get(id),
                (p) => new
                {
                    user = p
                });
        }


        [Allow(Role.Admin)]
        [Function("UpdateUser")]
        public async Task<IActionResult> RunUpdateUser(
            [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "user/{id}/update/")] HttpRequest req, string id)
        {
            User user = JsonConvert.DeserializeObject<User>(
                await new StreamReader(req.Body).ReadToEndAsync());
            user.Id = id;

            return Ok(
                () => (new DatabaseRepo<User>()).Update(user),
                (res) => new
                {
                    oldUser = ((Tuple<User, User>)res).Item1,
                    newUser = ((Tuple<User, User>)res).Item2,
                });
        }
    }
}
