using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Driver.Core.Configuration;
using MongoDB.Driver.Core.Events;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Channels;

namespace sma.plan
{
	// Every database read and write, with its data, kept for the record: who
	// made it, from which function, what it asked for and what came back. One
	// JSON line per call; DbLogWriter stores them in Blob Storage.
	//
	// Only when DB_LOG_ENABLED is "true". Otherwise nothing is subscribed, so it
	// costs nothing - keep it off for imports, which would log every insert.
	internal static class DbLog
	{
		public static readonly bool Enabled = string.Equals(
			Environment.GetEnvironmentVariable("DB_LOG_ENABLED"), "true", StringComparison.OrdinalIgnoreCase);

		// The app's reads and writes. Everything else the driver sends -
		// heartbeats, sign-in, closing cursors, indexes - is left out.
		private static readonly HashSet<string> Logged = new(StringComparer.Ordinal)
		{
			"find", "aggregate", "count", "distinct", "getMore",
			"insert", "update", "delete", "findAndModify",
		};

		// The driver's own bookkeeping in commands and replies, not data. Fields
		// starting with "$" ($db, $clusterTime...) are left out too.
		private static readonly HashSet<string> Noise = new(StringComparer.Ordinal)
		{
			"lsid", "txnNumber", "ok", "operationTime", "electionId", "opTime",
		};

		// Fields whose values are never stored, wherever they are. None is kept
		// today; this is so one added later doesn't end up in the logs.
		private static readonly Regex SecretName = new(
			"password|token|secret|apikey", RegexOptions.IgnoreCase | RegexOptions.Compiled);

		private static readonly JsonWriterSettings Json = new() { OutputMode = JsonOutputMode.RelaxedExtendedJson };

		// The function call being handled, so the driver's events - one handler
		// for the whole process - know whose call each command belongs to.
		internal sealed class Scope
		{
			public string Function;
			public string InvocationId;
			public string User;
			public bool Ended;
			public readonly List<(DateTime At, string Body)> Lines = new();
		}

		private static readonly AsyncLocal<Scope> current = new();

		// A command sent and not yet answered, by the driver's request id.
		private sealed class Pending
		{
			public Scope Scope;
			public DateTime At;
			public string Op;
			public string Collection;
			public string Command;
		}

		private static readonly ConcurrentDictionary<int, Pending> pending = new();

		// Finished lines, for DbLogWriter. Bounded, so a storage outage can't use
		// up the server's memory: past that the oldest lines are dropped.
		public static readonly Channel<string> Lines = Channel.CreateBounded<string>(
			new BoundedChannelOptions(200_000) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

		// Hooked onto the Mongo client in Database.
		public static void Subscribe(ClusterBuilder cluster)
		{
			cluster.Subscribe<CommandStartedEvent>(OnStarted);
			cluster.Subscribe<CommandSucceededEvent>(e => OnFinished(e.RequestId, e.Reply, null, e.Duration));
			cluster.Subscribe<CommandFailedEvent>(e => OnFinished(e.RequestId, null, e.Failure, e.Duration));
		}

		// A function call starts: its commands are kept until it ends, when the
		// caller is known.
		public static Scope Begin(string function, string invocationId)
		{
			var scope = new Scope { Function = function, InvocationId = invocationId };
			current.Value = scope;
			return scope;
		}

		// The call has ended: its lines, with who made it, go to the writer.
		// `user` is the caller's email; null when nobody was signed in.
		public static void End(Scope scope, string user)
		{
			List<(DateTime At, string Body)> lines;
			lock (scope)
			{
				scope.User = user;
				scope.Ended = true;
				lines = new List<(DateTime, string)>(scope.Lines);
				scope.Lines.Clear();
			}
			foreach ((DateTime at, string body) in lines)
			{
				Emit(at, scope, body);
			}
		}

		private static void OnStarted(CommandStartedEvent e)
		{
			if (!Logged.Contains(e.CommandName))
			{
				return;
			}

			// Never let logging break a database call.
			try
			{
				string collectionField = e.CommandName == "getMore" ? "collection" : e.CommandName;
				pending[e.RequestId] = new Pending
				{
					Scope = current.Value,
					At = DateTime.UtcNow,
					Op = e.CommandName,
					Collection = e.Command.GetValue(collectionField, BsonNull.Value).ToString(),
					Command = Clean(e.Command, collectionField),
				};
			}
			catch (Exception)
			{
			}
		}

		// The answer: what came back for a read, what was changed for a write.
		// Read here, not later - the driver reuses the reply's memory.
		private static void OnFinished(int requestId, BsonDocument reply, Exception failure, TimeSpan duration)
		{
			if (!pending.TryRemove(requestId, out Pending p))
			{
				return;
			}

			try
			{
				var body = new StringBuilder();
				body.Append("{\"op\":").Append(Quote(p.Op))
					.Append(",\"coll\":").Append(Quote(p.Collection))
					.Append(",\"ok\":").Append(failure == null ? "true" : "false")
					.Append(",\"ms\":").Append(((long)duration.TotalMilliseconds).ToString(CultureInfo.InvariantCulture))
					.Append(",\"cmd\":").Append(p.Command);
				if (failure != null)
				{
					body.Append(",\"error\":").Append(Quote(failure.Message));
				}
				else if (reply != null)
				{
					body.Append(",\"result\":").Append(Clean(reply));
				}
				body.Append('}');

				Add(p.Scope, p.At, body.ToString());
			}
			catch (Exception)
			{
			}
		}

		// Kept with its call until the call ends; straight to the writer when
		// there's no call (startup jobs) or it has already ended.
		private static void Add(Scope scope, DateTime at, string body)
		{
			if (scope != null)
			{
				lock (scope)
				{
					if (!scope.Ended)
					{
						scope.Lines.Add((at, body));
						return;
					}
				}
			}
			Emit(at, scope, body);
		}

		private static void Emit(DateTime at, Scope scope, string body)
		{
			string line = "{\"t\":" + Quote(at.ToString("o", CultureInfo.InvariantCulture))
				+ ",\"user\":" + Quote(scope == null ? "system" : scope.User)
				+ ",\"fn\":" + Quote(scope?.Function)
				+ ",\"inv\":" + Quote(scope?.InvocationId)
				+ "," + body.Substring(1);
			Lines.Writer.TryWrite(line);
		}

		// The document as JSON, without the driver's bookkeeping, `drop`ped
		// fields or secrets.
		private static string Clean(BsonDocument document, string drop = null)
		{
			var kept = new BsonDocument();
			foreach (BsonElement element in document)
			{
				if (element.Name.StartsWith("$", StringComparison.Ordinal) || Noise.Contains(element.Name) || element.Name == drop)
				{
					continue;
				}
				kept.Add(element);
			}
			return Redact(kept.ToJson(Json));
		}

		// Almost never needed, so only when a secret-like name appears somewhere
		// in the text: then the fields with such names are blanked.
		private static string Redact(string json)
		{
			if (!SecretName.IsMatch(json))
			{
				return json;
			}

			BsonDocument document = BsonDocument.Parse(json);
			RedactValue(document);
			return document.ToJson(Json);
		}

		private static void RedactValue(BsonValue value)
		{
			if (value is BsonDocument document)
			{
				foreach (BsonElement element in document.Elements.ToList())
				{
					if (SecretName.IsMatch(element.Name))
					{
						document[element.Name] = "***";
					}
					else
					{
						RedactValue(element.Value);
					}
				}
			}
			else if (value is BsonArray array)
			{
				foreach (BsonValue item in array)
				{
					RedactValue(item);
				}
			}
		}

		private static string Quote(string text) => System.Text.Json.JsonSerializer.Serialize(text);
	}
}
