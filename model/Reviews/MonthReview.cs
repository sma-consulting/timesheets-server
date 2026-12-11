using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using System;
using System.Collections.Generic;

namespace sma.plan
{
	// A month's review by the accounting admin - the "Complete review" on Staff
	// hours, once they've checked everyone's hours. One per month: completing
	// it creates a PendingReview for each billable project with hours, for its
	// PM. It can be completed again (say, for one project first, then the
	// rest); each time is kept in Completions.
	internal class MonthReview : GeneralModel
	{
		// "2026-11".
		public string Month { get; set; }

		// The latest completion: the TeamMember who clicked, and when.
		[BsonRepresentation(BsonType.ObjectId)]
		public string CompletedBy { get; set; }

		public DateTime CompletedAt { get; set; }

		// Every completion, oldest first.
		public List<MonthReviewCompletion> Completions { get; set; } = new List<MonthReviewCompletion>();
	}

	internal class MonthReviewCompletion
	{
		[BsonRepresentation(BsonType.ObjectId)]
		public string By { get; set; }

		public DateTime At { get; set; }

		// The one project it was completed for, or null for all of them.
		[BsonRepresentation(BsonType.ObjectId)]
		public string ProjectId { get; set; }

		// How many PendingReviews it created - projects that already had one
		// for the month aren't sent again.
		public int Created { get; set; }
	}
}
