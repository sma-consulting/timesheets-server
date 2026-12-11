using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace sma.plan
{
	internal class TimeEntry : GeneralModel
	{
		public TimeEntry() { }

		[BsonRepresentation(BsonType.ObjectId)]
		public string CustomerId { get; set; }

		[BsonRepresentation(BsonType.ObjectId)]
		public string ProjectId { get; set; }

		[BsonRepresentation(BsonType.ObjectId)]
		public string ProjectTaskId { get; set; }

		[BsonRepresentation(BsonType.ObjectId)]
		public string ProjectSubTaskId { get; set; }

		[BsonRepresentation(BsonType.ObjectId)]
		public string TeamMemberId { get; set; }

		public DateOnly Date { get; set; }

		public decimal Hours { get; set; }

		public string Notes { get; set; }

		public bool Billable { get; set; }

		// The project manager's say on whether this entry is billed, over its
		// sub-task's flag: true bills it, false makes it free, null (most
		// entries) follows the sub-task. Set on the review page only
		// (ReviewFunctions); kept by the server like Invoiced: an update carries
		// it over, and clears it when the entry moves to another sub-task.
		[BsonIgnoreIfNull]
		public bool? BillableOverride { get; set; }

		public DateTime? LastModified { get; set; }

		public string ModifiedBy { get; set; }

		// Billed on an issued invoice, and which one: set when the invoice is
		// issued, cleared if it's cancelled. The invoice's own list of what it
		// billed is the record; this is a copy on the entry, for finding time
		// not yet invoiced and for showing it. Kept by the server only, like
		// History: an update carries it over, whatever the client sends.
		public bool Invoiced { get; set; }

		[BsonRepresentation(BsonType.ObjectId)]
		public string InvoiceId { get; set; }

		// Locked by an admin by hand - time billed outside the app, or a month
		// checked and closed - when, and by whom (their user id). Locked time
		// can't be changed until it's unlocked. Kept by the server only, like
		// Invoiced: an update carries it over, whatever the client sends.
		public DateTime? LockedAt { get; set; }

		[BsonRepresentation(BsonType.ObjectId)]
		public string LockedBy { get; set; }

		// Earlier versions of this entry, oldest first. Kept by the server only:
		// TimeEntryService carries it across updates, so a client can't write or
		// erase it. Snapshots have none of their own, hence IgnoreIfNull.
		[BsonIgnoreIfNull]
		public List<TimeEntry> History { get; set; } = new List<TimeEntry>();

		//Get a clone of data for History, omitting the audit log itself
		public TimeEntry AuditClone()
		{
			return new TimeEntry
			{
				CustomerId = this.CustomerId,
				ProjectId = this.ProjectId,
				ProjectTaskId = this.ProjectTaskId,
				ProjectSubTaskId = this.ProjectSubTaskId,
				TeamMemberId = this.TeamMemberId,
				Date = this.Date,
				Hours = this.Hours,
				Notes = this.Notes,
				Billable = this.Billable,
				BillableOverride = this.BillableOverride,
				LastModified = this.LastModified,
				ModifiedBy = this.ModifiedBy,
				History = null,
			};
		}

		// Whether the parts a person can change are the same - not the audit
		// fields. An unchanged save (the week grid saves on every blur) shouldn't
		// add a history item.
		public bool SameAs(TimeEntry other)
		{
			return other != null
				&& CustomerId == other.CustomerId
				&& ProjectId == other.ProjectId
				&& ProjectTaskId == other.ProjectTaskId
				&& ProjectSubTaskId == other.ProjectSubTaskId
				&& TeamMemberId == other.TeamMemberId
				&& Date == other.Date
				&& Hours == other.Hours
				&& (Notes ?? "") == (other.Notes ?? "")
				&& Billable == other.Billable;
		}
	}
}
