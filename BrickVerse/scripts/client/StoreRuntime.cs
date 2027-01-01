// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.IO;
using System.Runtime.InteropServices;
using BrickVerse.Shared;
using Godot;

namespace BrickVerse.Client;

// Only load the fixed native library beside the installed player. A world or package
// cannot specify a DLL, a library search path or an entry point.
internal static unsafe class StoreRuntime
{
	private static nint _module;
	private static delegate* unmanaged[Cdecl]<ulong> _room, _owner, _inviteId;
	private static delegate* unmanaged[Cdecl]<int, ulong> _member;
	private static delegate* unmanaged[Cdecl]<int> _members, _busy, _invite;
	private static delegate* unmanaged[Cdecl]<int, int, int> _create;
	private static delegate* unmanaged[Cdecl]<ulong, int> _join;
	private static delegate* unmanaged[Cdecl]<void> _leave;
	private static delegate* unmanaged[Cdecl]<nint, int> _publish;
	private static delegate* unmanaged[Cdecl]<nint> _code, _error;
	private static string _launchInvitation = "";
	private static bool Steam => Available && Provider == "Steam" && _room != null;
	private static string Id(ulong value) => value == 0 ? "" : value.ToString();
	internal static string Room => Steam ? Id(_room()) : "";
	internal static string Owner => Steam ? Id(_owner()) : "";
	internal static int Members => Steam ? _members() : 0;
	internal static string Member(int index) => Steam && index > 0 ? Id(_member(index - 1)) : "";
	internal static string Invitation => !Steam ? "" : _inviteId() is > 0 ? Id(_inviteId()) : _launchInvitation;
	internal static string RoomError => Steam ? Marshal.PtrToStringUTF8(_error()) ?? "" : "";
	internal static string RoomCode => Steam ? Marshal.PtrToStringUTF8(_code()) ?? "" : "";
	internal static bool Busy => Steam && _busy() != 0;
	internal static bool Invite() => Steam && _invite() != 0;
	internal static bool Publish(string code) => Steam && code.Length == 16 && Send(_publish, code);
	internal static bool Create(int capacity, bool listed) => Steam && _create(capacity, listed ? 1 : 0) != 0;
	internal static bool Join(string lobby)
	{
		if (!Steam || !ulong.TryParse(lobby, out var id) || _join(id) == 0) return false;
		_launchInvitation = "";
		return true;
	}
	internal static void Leave() { if (Steam && !Busy) _leave(); }
	private static bool _attempted;
	private static delegate* unmanaged[Cdecl]<void> _tick, _stop;
	private static delegate* unmanaged[Cdecl]<nint> _account;
	private static delegate* unmanaged[Cdecl]<int> _login, _friends;
	private static delegate* unmanaged[Cdecl]<nint, int> _presence, _unlock;
	internal static string Provider { get; private set; } = "None";
	internal static bool Available => _module != 0;
	internal static string Account => Available ? Marshal.PtrToStringUTF8(_account()) ?? "" : "";
	internal static bool Login() => Available && _login() != 0;
	internal static bool Friends() => Available && _friends() != 0;
	internal static bool Presence(string text) => Send(_presence, text);
	internal static bool Unlock(string id) => Send(_unlock, id);

	private static bool Send(delegate* unmanaged[Cdecl]<nint, int> operation, string value)
	{
		if (!Available || Provider != "Steam" || value.Length > 255 || value.Contains((char)0)) return false;
		nint bytes = Marshal.StringToCoTaskMemUTF8(value);
		try { return operation(bytes) != 0; }
		finally { Marshal.FreeCoTaskMem(bytes); }
	}

	internal static void Start()
	{
		if (_attempted || !OperatingSystem.IsWindows() || OS.HasFeature("creator")) return;
		_attempted = true;
		string dir = Path.GetDirectoryName(OS.GetExecutablePath())!;
		string config = Path.Combine(dir, "store-runtime.txt");
		if (!File.Exists(config)) return;
		nint handle = 0;
		try
		{
			var app = uint.Parse(File.ReadAllText(config));
			Provider = app == 0 ? "Epic" : "Steam";
			handle = NativeLibrary.Load(Path.Combine(dir, "BrickVerseStore.dll"));
			nint Symbol(string name) => NativeLibrary.GetExport(handle, "bv_" + name);
			var init = (delegate* unmanaged[Cdecl]<uint, int>)Symbol("init");
			_tick = (delegate* unmanaged[Cdecl]<void>)Symbol("tick");
			_stop = (delegate* unmanaged[Cdecl]<void>)Symbol("stop");
			_login = (delegate* unmanaged[Cdecl]<int>)Symbol("login");
			_friends = (delegate* unmanaged[Cdecl]<int>)Symbol("friends");
			_account = (delegate* unmanaged[Cdecl]<nint>)Symbol("account");
			_presence = (delegate* unmanaged[Cdecl]<nint, int>)Symbol("presence");
			_unlock = (delegate* unmanaged[Cdecl]<nint, int>)Symbol("unlock");
			if (app != 0 && NativeLibrary.TryGetExport(handle, "bv_room", out _))
			{
				_room = (delegate* unmanaged[Cdecl]<ulong>)Symbol("room");
				_owner = (delegate* unmanaged[Cdecl]<ulong>)Symbol("owner");
				_inviteId = (delegate* unmanaged[Cdecl]<ulong>)Symbol("invite_id");
				_member = (delegate* unmanaged[Cdecl]<int, ulong>)Symbol("member");
				_members = (delegate* unmanaged[Cdecl]<int>)Symbol("members");
				_busy = (delegate* unmanaged[Cdecl]<int>)Symbol("busy");
				_invite = (delegate* unmanaged[Cdecl]<int>)Symbol("invite");
				_create = (delegate* unmanaged[Cdecl]<int, int, int>)Symbol("create");
				_join = (delegate* unmanaged[Cdecl]<ulong, int>)Symbol("join");
				_leave = (delegate* unmanaged[Cdecl]<void>)Symbol("leave");
				_publish = (delegate* unmanaged[Cdecl]<nint, int>)Symbol("set_room_code");
				_code = (delegate* unmanaged[Cdecl]<nint>)Symbol("room_code");
				_error = (delegate* unmanaged[Cdecl]<nint>)Symbol("error");
				var args = OS.GetCmdlineArgs();
				int index = Array.IndexOf(args, "+connect_lobby");
				if (index >= 0 && index + 1 < args.Length && ulong.TryParse(args[index + 1], out var invite))
					_launchInvitation = Id(invite);
			}
			if (init(app) == 0) throw new InvalidOperationException("SDK rejected initialization.");
			_module = handle;
			Globals.BeforeQuit += Shutdown;
		}
		catch (Exception ex)
		{
			if (handle != 0) NativeLibrary.Free(handle);
			GD.PushWarning("Store initialization failed: " + ex.Message);
		}
	}

	internal static void Tick() { if (Available) _tick(); }
	private static void Shutdown()
	{
		Globals.BeforeQuit -= Shutdown;
		_stop();
		NativeLibrary.Free(_module);
		_module = 0;
	}
}
