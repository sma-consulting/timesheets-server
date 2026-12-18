using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Middleware;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Threading.Tasks;

namespace sma.plan
{
	// Runs first, around every function, when database logging is on: the
	// call's database commands are gathered while it runs, then handed to the
	// writer with the function's name and who called it (see DbLog).
	internal class DbLogMiddleware : IFunctionsWorkerMiddleware
	{
		public async Task Invoke(FunctionContext context, FunctionExecutionDelegate next)
		{
			DbLog.Scope scope = DbLog.Begin(context.FunctionDefinition.Name, context.InvocationId);
			try
			{
				await next(context);
			}
			finally
			{
				DbLog.End(scope, CallerEmail(context));
			}
		}

		// From the request's own sign-in header, so no database read. Null when
		// nobody was signed in.
		private static string CallerEmail(FunctionContext context)
		{
			try
			{
				return context.InstanceServices.GetService<ISecurityService>()?.GetCurrentEmail();
			}
			catch (Exception)
			{
				return null;
			}
		}
	}
}
