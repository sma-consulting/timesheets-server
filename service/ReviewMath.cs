using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace sma.plan
{
	// A project's month for its review: the totals, and a fingerprint of the
	// entries behind them. The same here whether the review is being created,
	// regenerated or approved, so they can be compared.
	internal static class ReviewMath
	{
		// A review's month ("2026-10") as its first and last days.
		public static (DateOnly From, DateOnly To) MonthDays(string month)
		{
			DateOnly from = DateOnly.ParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);
			return (from, from.AddMonths(1).AddDays(-1));
		}

		// `entries` are the project's time entries in the month, `expenses` its
		// approved expenses in it - only the billable ones are counted, as only
		// they go on the invoice.
		public static ReviewTotals Totals(IEnumerable<TimeEntry> entries, ProjectPricing pricing, IEnumerable<Expense> expenses)
		{
			var total = new PricedTotal();
			int count = 0;
			foreach (TimeEntry entry in entries)
			{
				total.Add(pricing.Price(entry));
				count++;
			}
			return new ReviewTotals
			{
				Hours = total.Hours,
				BillableHours = total.BillableHours,
				Amount = total.Amount,
				UnpricedHours = total.UnpricedHours,
				Expenses = expenses.Where(e => e.Billable).Sum(e => e.Amount),
				Entries = count,
			};
		}

		// The entries as counted, in id order.
		public static List<ReviewEntrySnap> Snapshot(IEnumerable<TimeEntry> entries)
		{
			return entries
				.OrderBy(e => e.Id, StringComparer.Ordinal)
				.Select(e => new ReviewEntrySnap
				{
					Id = e.Id,
					TeamMemberId = e.TeamMemberId,
					Date = e.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
					ProjectSubTaskId = e.ProjectSubTaskId,
					Hours = e.Hours,
					Billable = e.BillableOverride,
				})
				.ToList();
		}

		// Which entries were added, deleted or changed between two counts - at
		// most `max` listed, and how many more there were.
		public static (List<ReviewEntryChange> Changes, int More) Diff(
			List<ReviewEntrySnap> before, List<ReviewEntrySnap> after, int max)
		{
			Dictionary<string, ReviewEntrySnap> was = before.Where(s => s.Id != null).ToDictionary(s => s.Id);
			Dictionary<string, ReviewEntrySnap> now = after.Where(s => s.Id != null).ToDictionary(s => s.Id);
			var changes = new List<ReviewEntryChange>();
			int total = 0;
			void Add(ReviewEntrySnap b, ReviewEntrySnap a)
			{
				total++;
				if (changes.Count < max)
				{
					changes.Add(new ReviewEntryChange { Before = b, After = a });
				}
			}
			foreach (ReviewEntrySnap a in after)
			{
				if (a.Id == null)
				{
					continue;
				}
				if (!was.TryGetValue(a.Id, out ReviewEntrySnap b))
				{
					Add(null, a);
				}
				else if (b.TeamMemberId != a.TeamMemberId || b.Date != a.Date || b.ProjectSubTaskId != a.ProjectSubTaskId
					|| b.Hours != a.Hours || b.Billable != a.Billable)
				{
					Add(b, a);
				}
			}
			foreach (ReviewEntrySnap b in before)
			{
				if (b.Id != null && !now.ContainsKey(b.Id))
				{
					Add(b, null);
				}
			}
			return (changes, total - changes.Count);
		}

		// What the PM's ticks changed: entries their sub-task bills that the PM
		// made free, and ones it doesn't that they made billable. A tick that
		// matches the sub-task isn't a change. A made-free entry is priced as
		// if billed, for what it would have been worth.
		public static ReviewChanges Changes(IEnumerable<TimeEntry> entries, ProjectPricing pricing)
		{
			var changes = new ReviewChanges();
			foreach (TimeEntry e in entries)
			{
				bool byDefault = pricing.IsBillable(e.ProjectSubTaskId);
				if (e.BillableOverride == false && byDefault)
				{
					changes.FreeEntries++;
					changes.FreeHours += e.Hours;
					e.BillableOverride = null;
					changes.FreeAmount += pricing.Price(e).Amount;
					e.BillableOverride = false;
				}
				else if (e.BillableOverride == true && !byDefault)
				{
					changes.BillableEntries++;
					changes.BillableHours += e.Hours;
					changes.BillableAmount += pricing.Price(e).Amount;
				}
			}
			return changes;
		}

		// A short code from every entry - who, which day, which sub-task, how
		// many hours and what they're worth - so any change to any of them (or
		// an entry added or removed, or a rate changed) gives another code, even
		// when the totals come out the same: 2 hours moved from one person or
		// day to another. The entries are taken in id order, so the order they
		// were read in doesn't matter.
		public static string Fingerprint(IEnumerable<TimeEntry> entries, ProjectPricing pricing)
		{
			var text = new StringBuilder();
			foreach (TimeEntry e in entries.OrderBy(e => e.Id, StringComparer.Ordinal))
			{
				PricedEntry priced = pricing.Price(e);
				text.Append(e.Id).Append('|')
					.Append(e.TeamMemberId).Append('|')
					.Append(e.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append('|')
					.Append(e.ProjectSubTaskId).Append('|')
					.Append(e.Hours.ToString(CultureInfo.InvariantCulture)).Append('|')
					.Append(priced.Status).Append('|')
					.Append(priced.Amount.ToString(CultureInfo.InvariantCulture)).Append('\n');
			}
			byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()));
			return Convert.ToHexString(hash).ToLowerInvariant();
		}
	}
}
