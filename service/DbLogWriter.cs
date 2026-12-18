using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Specialized;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace sma.plan
{
	// Stores DbLog's lines in Blob Storage, in the background so no request
	// waits for it: a couple of seconds after lines arrive, and again when the
	// server shuts down. One file per hour per server instance -
	// yyyy/MM/dd/HH-<instance>.jsonl.gz - so instances never write to the same
	// file. Each write adds a gzip part to the file's end; gunzip and .NET read
	// the parts as one file.
	internal class DbLogWriter : BackgroundService
	{
		// Before compression; one write's lines.
		private const int MaxBatchChars = 16 * 1024 * 1024;

		// Lines kept for another try after failed writes. Past this the oldest
		// are dropped, so a long outage can't use up the server's memory.
		private const long MaxHeldChars = 64L * 1024 * 1024;

		private static readonly TimeSpan Gather = TimeSpan.FromSeconds(2);

		private readonly Func<BlobContainerClient> _containerFactory;
		private readonly ILogger _logger;
		private readonly string _instance;
		private readonly SemaphoreSlim _flushing = new(1, 1);
		private readonly List<string> _held = new();

		private BlobContainerClient _container;
		private string _blobName;
		private AppendBlobClient _blob;

		// The container is made on first use, so a storage problem shows as a
		// warning in the logs rather than stopping the server from starting.
		public DbLogWriter(Func<BlobContainerClient> containerFactory, ILogger<DbLogWriter> logger)
		{
			_containerFactory = containerFactory;
			_logger = logger;

			string instance = Environment.GetEnvironmentVariable("WEBSITE_INSTANCE_ID");
			instance = string.IsNullOrEmpty(instance) ? Environment.MachineName : instance[..Math.Min(12, instance.Length)];
			_instance = instance + "-" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
		}

		protected override async Task ExecuteAsync(CancellationToken stoppingToken)
		{
			try
			{
				while (await DbLog.Lines.Reader.WaitToReadAsync(stoppingToken))
				{
					await Task.Delay(Gather, stoppingToken);
					await FlushAsync(CancellationToken.None);
				}
			}
			catch (OperationCanceledException)
			{
				// Shutting down: StopAsync stores what's left.
			}
		}

		public override async Task StopAsync(CancellationToken cancellationToken)
		{
			await base.StopAsync(cancellationToken);
			await FlushAsync(cancellationToken);
		}

		private async Task FlushAsync(CancellationToken cancellationToken)
		{
			await _flushing.WaitAsync(cancellationToken);
			try
			{
				var lines = new List<string>(_held);
				_held.Clear();
				while (DbLog.Lines.Reader.TryRead(out string line))
				{
					lines.Add(line);
				}
				if (lines.Count > 0)
				{
					await AppendAsync(lines, cancellationToken);
				}
			}
			finally
			{
				_flushing.Release();
			}
		}

		// In parts of at most MaxBatchChars, each one append. When one fails, it
		// and the rest are kept for the next try.
		private async Task AppendAsync(List<string> lines, CancellationToken cancellationToken)
		{
			int start = 0;
			while (start < lines.Count)
			{
				int end = start;
				long chars = 0;
				while (end < lines.Count && (end == start || chars + lines[end].Length < MaxBatchChars))
				{
					chars += lines[end].Length + 1;
					end++;
				}

				try
				{
					AppendBlobClient blob = await BlobAsync(cancellationToken);
					byte[] block = Compress(lines, start, end);
					while (block.Length > blob.AppendBlobMaxAppendBlockBytes && end - start > 1)
					{
						end = start + (end - start) / 2;
						block = Compress(lines, start, end);
					}

					if (block.Length > blob.AppendBlobMaxAppendBlockBytes)
					{
						_logger.LogWarning("A database log line of {Chars} characters is too large to store; it was left out.", lines[start].Length);
					}
					else
					{
						using var stream = new MemoryStream(block);
						await blob.AppendBlockAsync(stream, cancellationToken: cancellationToken);
					}
					start = end;
				}
				catch (Exception ex)
				{
					_logger.LogWarning(ex, "Couldn't store {Count} database log lines; they'll be tried again with the next ones.", lines.Count - start);
					Hold(lines, start);
					return;
				}
			}
		}

		private void Hold(List<string> lines, int start)
		{
			long chars = 0;
			int from = lines.Count;
			while (from > start && chars + lines[from - 1].Length <= MaxHeldChars)
			{
				from--;
				chars += lines[from].Length;
			}
			if (from > start)
			{
				_logger.LogWarning("Dropped {Count} database log lines that couldn't be stored.", from - start);
			}
			_held.AddRange(lines.GetRange(from, lines.Count - from));
		}

		// This hour's file, made when it's first needed.
		private async Task<AppendBlobClient> BlobAsync(CancellationToken cancellationToken)
		{
			string name = DateTime.UtcNow.ToString("yyyy/MM/dd/HH", CultureInfo.InvariantCulture) + "-" + _instance + ".jsonl.gz";
			if (name == _blobName)
			{
				return _blob;
			}

			if (_container == null)
			{
				BlobContainerClient container = _containerFactory();
				await container.CreateIfNotExistsAsync(cancellationToken: cancellationToken); // private by default
				_container = container;
			}

			AppendBlobClient blob = _container.GetAppendBlobClient(name);
			await blob.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
			_blob = blob;
			_blobName = name;
			return blob;
		}

		private static byte[] Compress(List<string> lines, int start, int end)
		{
			using var output = new MemoryStream();
			using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
			using (var writer = new StreamWriter(gzip, new UTF8Encoding(false)))
			{
				for (int i = start; i < end; i++)
				{
					writer.Write(lines[i]);
					writer.Write('\n');
				}
			}
			return output.ToArray();
		}
	}
}
