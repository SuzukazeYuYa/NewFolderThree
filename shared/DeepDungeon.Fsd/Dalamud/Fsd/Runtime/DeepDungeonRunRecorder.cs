using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace DeepDungeon.Fsd.Dalamud.Runtime
{
	/// <summary>
	/// 執行紀錄（run log）寫入器。紀錄只用於觀察，任何檔案錯誤（被其他程式佔用、
	/// 目錄不可寫、序列化失敗）都不得往外拋，否則會讓掛機整體停止。
	/// </summary>
	internal sealed class DeepDungeonRunRecorder : IDisposable
	{
		internal const int MaxRetainedRunLogFiles = 10;
		private const int ReopenDelayMilliseconds = 1000;

		private readonly string _filePath;
		private readonly JsonSerializerOptions _jsonOptions = new()
		{
			WriteIndented = false
		};
		private StreamWriter? _writer;
		private bool _disposed;
		private long _nextReopenAt;
		private bool _reportedOpen, _reportedWrite, _reportedSerialize;

		public DeepDungeonRunRecorder(string sessionName)
		{
			StartedAtUtc = DateTime.UtcNow;
			string timestamp = StartedAtUtc.ToString("yyyyMMdd-HHmmss");
			string logDir = GetLogDirectory();
			string safeSessionName = SanitizeFileSegment(sessionName);
			_filePath = Path.Combine(logDir, $"{timestamp}-{safeSessionName}.jsonl");
			try
			{
				Directory.CreateDirectory(logDir);
				// Several clients can return from the same instance in the same second.
				// Reserve the file atomically, even if the previous writer already closed.
				try
				{
					using (File.Open(_filePath, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite)) { }
				}
				catch (IOException) when (File.Exists(_filePath))
				{
					_filePath = Path.Combine(logDir, $"{timestamp}-{Guid.NewGuid():N}-{safeSessionName}.jsonl");
				}
				_writer = Open(append: false);
			}
			catch (Exception ex)
			{
				// 建立失敗只影響紀錄，不影響掛機。之後每次寫入都會嘗試重新開啟。
				_nextReopenAt = Environment.TickCount64 + ReopenDelayMilliseconds;
				ReportOpenFailure(ex);
			}
			try
			{
				RetainApplicableRunLogFiles(logDir, _filePath);
			}
			catch (Exception ex)
			{
				Service.Log.Warning($"[RunRecorder] 清理旧记录失败（忽略）：{ex.Message}");
			}
		}

		public string FilePath => _filePath;
		public DateTime StartedAtUtc { get; }

		public static string GetLogDirectory()
		{
			var baseDir = Service.PluginInterface.GetPluginConfigDirectory();
			return Path.Combine(baseDir, "DeepDungeonRuns");
		}

		internal static void RetainApplicableRunLogFiles(string logDirectory, string activeFilePath,
			string searchPattern = "*.jsonl")
		{
			string[] paths = Directory.GetFiles(logDirectory, searchPattern);
			if (paths.Length <= MaxRetainedRunLogFiles)
				return;

			string activeFullPath = Path.GetFullPath(activeFilePath);
			var entries = new FileInfo[paths.Length];
			for (int i = 0; i < paths.Length; i++)
				entries[i] = new FileInfo(paths[i]);

			Array.Sort(entries, CompareNewestFirst);

			var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
			{
				activeFullPath
			};

			for (int i = 0; i < entries.Length && keep.Count < MaxRetainedRunLogFiles; i++)
				keep.Add(entries[i].FullName);

			for (int i = 0; i < entries.Length; i++)
			{
				if (keep.Contains(entries[i].FullName))
					continue;
				try
				{
					entries[i].Delete();
				}
				catch (Exception ex)
				{
					// 舊紀錄被其他程式佔用時留下即可，不能因此中斷執行。
					Service.Log.Warning($"[RunRecorder] 无法删除旧记录 {entries[i].Name}（忽略）：{ex.Message}");
				}
			}
		}

		private static int CompareNewestFirst(FileInfo left, FileInfo right)
		{
			int byTime = right.LastWriteTimeUtc.CompareTo(left.LastWriteTimeUtc);
			if (byTime != 0)
				return byTime;
			return string.CompareOrdinal(right.Name, left.Name);
		}

		public void Record(string eventType, object? data)
		{
			if (_disposed)
				return;

			string json;
			try
			{
				var envelope = new
				{
					timestampUtc = DateTime.UtcNow,
					eventType,
					data
				};
				json = JsonSerializer.Serialize(envelope, _jsonOptions);
			}
			catch (Exception ex)
			{
				if (!_reportedSerialize)
				{
					_reportedSerialize = true;
					Service.Log.Warning($"[RunRecorder] 记录序列化失败，该事件略过（之后同类错误不再提示）：{ex.Message}");
				}
				return;
			}

			var writer = _writer ?? Reopen();
			if (writer == null)
				return;

			try
			{
				writer.WriteLine(json);
			}
			catch (Exception ex)
			{
				// 檔案被其他程式鎖住時（例如同步工具、防毒、另一個記錄程式），
				// 關掉目前寫入器並在稍後重開，期間紀錄略過，掛機繼續。
				try { writer.Dispose(); } catch { }
				if (ReferenceEquals(_writer, writer))
					_writer = null;
				_nextReopenAt = Environment.TickCount64 + ReopenDelayMilliseconds;
				if (!_reportedWrite)
				{
					_reportedWrite = true;
					Service.Log.Warning($"[RunRecorder] 写入记录失败，稍后自动重试（不影响挂机）：{ex.Message}");
				}
			}
		}

		public void Dispose()
		{
			if (_disposed)
				return;

			_disposed = true;
			try { _writer?.Dispose(); } catch { }
			_writer = null;
		}

		private StreamWriter? Reopen()
		{
			long now = Environment.TickCount64;
			if (now < _nextReopenAt)
				return null;
			_nextReopenAt = now + ReopenDelayMilliseconds;
			try
			{
				_writer = Open(append: true);
				return _writer;
			}
			catch (Exception ex)
			{
				ReportOpenFailure(ex);
				return null;
			}
		}

		private StreamWriter Open(bool append)
		{
			try
			{
				Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
			}
			catch
			{
				// 目錄已存在時不需要建立；真的不可寫時交給下面的 FileStream 回報。
			}
			// FileShare.ReadWrite：允許同時讀取（紀錄匯出）與其他程式附加，
			// 避免因為共享模式互斥而整份紀錄寫不進去。
			var stream = new FileStream(_filePath, append ? FileMode.Append : FileMode.Create,
				FileAccess.Write, FileShare.ReadWrite, 4096, FileOptions.None);
			return new StreamWriter(stream, new UTF8Encoding(false))
			{
				AutoFlush = true
			};
		}

		private void ReportOpenFailure(Exception ex)
		{
			if (_reportedOpen)
				return;
			_reportedOpen = true;
			Service.Log.Warning($"[RunRecorder] 无法开启记录档 {_filePath}，会持续重试（不影响挂机）：{ex.Message}");
		}

		private static string SanitizeFileSegment(string value)
		{
			if (string.IsNullOrWhiteSpace(value))
				return "run";

			var invalid = Path.GetInvalidFileNameChars();
			var chars = value.ToCharArray();
			for (int i = 0; i < chars.Length; i++)
			{
				if (Array.IndexOf(invalid, chars[i]) >= 0)
				{
					chars[i] = '_';
				}
			}

			return new string(chars);
		}
	}
}
