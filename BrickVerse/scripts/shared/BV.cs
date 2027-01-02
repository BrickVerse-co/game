// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using BrickVerse.Datamodel;
using BrickVerse.Scripting;
using Godot;
#if CREATOR
using BrickVerse.Creator.UI;
#endif


namespace BrickVerse.Shared;

public static class BV
{
	private const int RecentLogLimit = 250;
	private static readonly object RecentLogLock = new();
	private static readonly Queue<string> RecentLogs = new();
	public static int OwnerThreadId { get; private set; }
	public static bool IsServer { get; set; } = false;

	static BV()
	{
		OwnerThreadId = System.Environment.CurrentManagedThreadId;
	}

	public static void Print(params object?[] str)
	{
		string result = "";
		if (IsServer)
		{
			result += "[SERVER] ";
		}
		else
		{
			result += "[CLIENT] ";
		}

		foreach (object? s in str)
		{
			result += s?.ToString();
		}
		if (Globals.GDAvailable)
		{
			GD.Print(result);
		}
		else
		{
			Console.WriteLine("[WARN] " + result);
		}
		DispatchLog(new() { Content = result, LogType = LogDispatcher.LogTypeEnum.Info });
	}

	/// <summary>
	/// Verbose printing
	/// </summary>
	/// <param name="str"></param>
	public static void PrintV(params object?[] str)
	{
		string result = "";
		if (IsServer)
		{
			result += "[SERVER] ";
		}
		else
		{
			result += "[CLIENT] ";
		}

		foreach (object? s in str)
		{
			result += s?.ToString();
		}

		if (Globals.GDAvailable)
		{
			GD.Print(result);
		}
		else
		{
			Console.WriteLine("[WARN] " + result);
		}
		DispatchLog(new() { Content = result, LogType = LogDispatcher.LogTypeEnum.Info });
	}

	public static void PrintWarn(params object?[] str)
	{
		string result = "";
		if (IsServer)
		{
			result += "[SERVER] ";
		}
		else
		{
			result += "[CLIENT] ";
		}

		foreach (object? s in str)
		{
			result += s?.ToString();
		}

		if (Globals.GDAvailable)
		{
			GD.PrintRich($"[color=yellow][WARN] {result}[/color]");
		}
		else
		{
			Console.WriteLine("[WARN] " + result);
		}
		DispatchLog(new() { Content = result, LogType = LogDispatcher.LogTypeEnum.Warning });
	}

	public static void PrintErr(params object?[] str)
	{
		string result = "";
		if (IsServer)
		{
			result += "[SERVER] ";
		}
		else
		{
			result += "[CLIENT] ";
		}

		foreach (object? s in str)
		{
			result += s?.ToString();
		}

		if (Globals.GDAvailable)
		{
			GD.PrintRich($"[color=red][ERROR] {result}[/color]");
			GD.PushError(result);
		}
		else
		{
			Console.WriteLine("[ERROR] " + result);
		}
		DispatchLog(new() { Content = result, LogType = LogDispatcher.LogTypeEnum.Error });
	}

	/// <summary>
	/// Print error verbose
	/// </summary>
	/// <param name="str"></param>
	public static void PrintErrV(params object?[] str)
	{
		string result = "";
		if (IsServer)
		{
			result += "[SERVER] ";
		}
		else
		{
			result += "[CLIENT] ";
		}

		foreach (object? s in str)
		{
			result += s?.ToString();
		}

		if (Globals.GDAvailable)
		{
			GD.PrintRich($"[color=red][ERROR] {result}[/color]");
			GD.PushError(result);
		}
		else
		{
			Console.WriteLine("[ERROR] " + result);
		}
		DispatchLog(new() { Content = result, LogType = LogDispatcher.LogTypeEnum.Error });
	}

	/// <summary>
	/// Writes to stdout and the recent log buffer only, for callers that dispatch their own log entry.
	/// </summary>
	internal static void WriteLocal(LogDispatcher.LogTypeEnum type, string message)
	{
		string result = (IsServer ? "[SERVER] " : "[CLIENT] ") + message;
		if (!Globals.GDAvailable)
			Console.WriteLine(result);
		else if (type == LogDispatcher.LogTypeEnum.Error)
		{
			GD.PrintRich($"[color=red][ERROR] {result}[/color]");
			GD.PushError(result);
		}
		else if (type == LogDispatcher.LogTypeEnum.Warning)
			GD.PrintRich($"[color=yellow][WARN] {result}[/color]");
		else
			GD.Print(result);
		Remember(type, result);
	}

	private static void Remember(LogDispatcher.LogTypeEnum type, string content)
	{
		lock (RecentLogLock)
		{
			RecentLogs.Enqueue($"[{DateTime.UtcNow:O}] [{type}] {content}");
			while (RecentLogs.Count > RecentLogLimit)
				RecentLogs.Dequeue();
		}
	}

	public static void DispatchLog(LogDispatcher.LogData data)
	{
		Remember(data.LogType, data.Content);
		try
		{
			LogDispatcher? logger =
				data.LogType != LogDispatcher.LogTypeEnum.Info
					? World.Current?.ScriptService?.Logger
					: null;
#if CREATOR
			// The logger writes to the console itself; only write directly when there is none.
			// TODO: Turn this into an event instead?
			if (logger == null)
				CallOnMainThread(() =>
				{
					DebugConsole.Singleton?.NewLog(data);
				});
#endif
			logger?.DispatchLog(data);
		}
		catch (Exception ex)
		{
			// Failed to dispatch log
			if (Globals.GDAvailable)
			{
				GD.PrintRich($"[color=red][ERROR] [Log Dispatch] {ex}[/color]");
			}
			else
			{
				Console.WriteLine("[ERROR] [Log Dispatch] " + ex);
			}
		}
	}

	public static string GetRecentLogs()
	{
		lock (RecentLogLock)
			return string.Join(System.Environment.NewLine, RecentLogs);
	}

	public static bool IsMainThread()
	{
		return System.Environment.CurrentManagedThreadId == OwnerThreadId;
	}

	public static void CallOnMainThread(Action a)
	{
		if (IsMainThread() || !Globals.GDAvailable)
		{
			a();
		}
		else
		{
			Callable.From(a).CallDeferred();
		}
	}

	public static void CallDeferred(Action a)
	{
		if (!Globals.GDAvailable)
		{
			a();
		}
		else
		{
			Callable.From(a).CallDeferred();
		}
	}
}
