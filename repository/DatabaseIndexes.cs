using MongoDB.Driver;
using System;
using System.Linq.Expressions;

namespace sma.plan
{
	// Indexes on the fields our queries filter by. The MongoDB API only indexes
	// _id by default, so without these a filtered query still reads the whole
	// collection on the server. Creating an index that already exists does
	// nothing, so this runs at every startup and only does work the first time
	// it meets a database (local, sandbox, production).
	//
	// Only collections that grow are indexed. Users, roles, customers and the
	// like stay small enough that reading them all costs nothing, and every
	// index adds a little to each write.
	internal static class DatabaseIndexes
	{
		public static void Ensure(Action<string, Exception> warn)
		{
			// The timesheet and PM views, invoice entries, and the task and
			// sub-task delete checks.
			On<TimeEntry>(warn, e => e.TeamMemberId, e => e.ProjectId,
				e => e.ProjectTaskId, e => e.ProjectSubTaskId);

			// "My expenses", the PM expense report, and the claims waiting for
			// review on Approvals.
			On<Expense>(warn, e => e.TeamMemberId, e => e.ProjectId, e => e.Status);

			// Which projects someone manages - checked on most PM requests.
			On<Project>(warn, p => p.ProjectManagerId);
			// ... or co-manages, for the same check.
			On<Project>(warn, p => p.CoProjectManagerIds);

			// Who's on which project - checked on most requests from staff, and on
			// every time entry saved.
			On<ProjectAssignment>(warn, a => a.TeamMemberId, a => a.ProjectId);

			// A project's subprojects and sub-tasks - the Time Log's task picker,
			// project pages and invoices.
			On<ProjectTask>(warn, t => t.ProjectId);
			On<ProjectSubTask>(warn, s => s.ProjectId, s => s.ProjectTaskId);

			// A project's invoices, and the issued ones - the Invoices page,
			// Financials and the reports. ProjectIds is a list: each project in it
			// is indexed.
			On<Invoice>(warn, i => i.ProjectId, i => i.ProjectIds, i => i.Issued);

			// A span of days: Staff hours' month, the Time Log's week, a report's
			// period, the Invoices page's last 12 months.
			OnDate<TimeEntry>(warn, nameof(TimeEntry.Date));
			OnDate<Expense>(warn, nameof(Expense.Date));
			OnDate<Invoice>(warn, nameof(Invoice.Month));

			// Month reviews: one per month, and one review per project and month
			// - unique, so completing a month twice can't send a project twice.
			// A PM's reviews are looked up by them.
			Unique<MonthReview>(warn, "Month", Builders<MonthReview>.IndexKeys.Ascending(r => r.Month));
			Unique<PendingReview>(warn, "Month+ProjectId", Builders<PendingReview>.IndexKeys
				.Ascending(r => r.Month)
				.Ascending(r => r.ProjectId));
			On<PendingReview>(warn, r => r.ProjectManagerId);
			// A PM's reviews are found by their projects (the PM now, not who
			// they were sent to).
			On<PendingReview>(warn, r => r.ProjectId);
		}

		// A unique index: the database refuses a second document with the same
		// values.
		private static void Unique<T>(Action<string, Exception> warn, string name, IndexKeysDefinition<T> keys)
			where T : GeneralModel
		{
			try
			{
				Database.GetCollection<T>().Indexes.CreateOne(new CreateIndexModel<T>(
					keys, new CreateIndexOptions { Unique = true }));
			}
			catch (Exception ex)
			{
				warn(typeof(T).Name + "." + name, ex);
			}
		}

		// Dates are stored as { Year, Month, Day } and asked for on those parts
		// (DatabaseRepo.DateBetween), so one index over the three, in that order.
		private static void OnDate<T>(Action<string, Exception> warn, string field)
			where T : GeneralModel
		{
			try
			{
				Database.GetCollection<T>().Indexes.CreateOne(new CreateIndexModel<T>(
					Builders<T>.IndexKeys
						.Ascending(field + ".Year")
						.Ascending(field + ".Month")
						.Ascending(field + ".Day")));
			}
			catch (Exception ex)
			{
				warn(typeof(T).Name + "." + field, ex);
			}
		}

		// One index per field, each created on its own so that one failing
		// doesn't stop the rest. Queries still work without an index, just slower.
		private static void On<T>(Action<string, Exception> warn, params Expression<Func<T, object>>[] fields)
			where T : GeneralModel
		{
			var collection = Database.GetCollection<T>();
			foreach (var field in fields)
			{
				try
				{
					collection.Indexes.CreateOne(new CreateIndexModel<T>(
						Builders<T>.IndexKeys.Ascending(field)));
				}
				catch (Exception ex)
				{
					warn(typeof(T).Name + "." + FieldName(field), ex);
				}
			}
		}

		// "TeamMemberId" from e => e.TeamMemberId, for the log.
		private static string FieldName<T>(Expression<Func<T, object>> field)
		{
			Expression body = field.Body is UnaryExpression convert ? convert.Operand : field.Body;
			return body is MemberExpression member ? member.Member.Name : field.ToString();
		}
	}
}
