// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.Text;
using System.Threading.Tasks;
using BrickVerse.Attributes;
using Godot;

namespace BrickVerse.Datamodel.Services;

public sealed partial class CloudworksService
{
	private Uri? _endpoint;
	private WebSocketPeer? _peer;
	private PacketPeerUdp? _udp;
	private PacketPeerDtls? _datagrams;
	private PacketPeer? Active => (PacketPeer?)_datagrams ?? _peer;
	private bool Open => _datagrams?.GetStatus() == PacketPeerDtls.Status.Connected ||
		_peer?.GetReadyState() == WebSocketPeer.State.Open;
	private bool _opening;
	private int _generation;
	private ulong _deadline;
	[ScriptProperty] public int PacketLimit => UsesDatagrams ? 1100 : 16384;
	[ScriptProperty] public bool UsesDatagrams => _endpoint?.Scheme == "dtls";

	[ScriptProperty] public bool UsesCustomServer => _endpoint != null;
	[ScriptProperty] public string ConnectionState => Open ? "Open" : _opening ? "Connecting" : "Closed";
	[ScriptProperty] public int PendingPackets => Active?.GetAvailablePacketCount() ?? 0;
	[ScriptProperty] public string TransportError { get; private set; } = "";

	internal static Uri ParseEndpoint(string endpoint)
	{
		if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Host.Length == 0 ||
			uri.UserInfo != "" || uri.Fragment != "" || uri.Query != "" || uri.Port < 1 ||
			(uri.Scheme != "wss" && !(uri.Scheme == "dtls" && uri.AbsolutePath is "" or "/")))
			throw new ArgumentException("Use wss://host/path or dtls://host:port without credentials or query parameters.");
		return uri;
	}

	internal void ConfigureTransport(string endpoint) => _endpoint = ParseEndpoint(endpoint);

	[ScriptMethod]
	public async Task<bool> ConnectAsync()
	{
		if (_endpoint == null || _opening || Active != null) return false;
		int attempt = ++_generation;
		_opening = true;
		TransportError = "";
		try
		{
			var https = new UriBuilder(_endpoint) { Scheme = "https" };
			await HttpService.ValidateUrlAsync(https.Uri.AbsoluteUri, false);
			if (attempt != _generation) return false;
			Error result;
			if (UsesDatagrams)
			{
				_udp = new PacketPeerUdp();
				result = _udp.ConnectToHost(_endpoint.IdnHost, _endpoint.Port);
				if (result == Error.Ok)
				{
					_datagrams = new PacketPeerDtls();
					result = _datagrams.ConnectToPeer(_udp, _endpoint.IdnHost, TlsOptions.Client());
				}
			}
			else
			{
				_peer = new WebSocketPeer { InboundBufferSize = 262144, OutboundBufferSize = 262144, MaxQueuedPackets = 128 };
				result = _peer.ConnectToUrl(_endpoint.AbsoluteUri);
			}
			if (result != Error.Ok) throw new InvalidOperationException(result.ToString());
			_deadline = Time.GetTicksMsec() + 15000;
			while (attempt == _generation && !Open && Active != null)
				await Task.Delay(20);
			return attempt == _generation && Open;
		}
		catch (Exception error)
		{
			if (attempt == _generation) { TransportError = error.Message; Disconnect(); }
			return false;
		}
		finally { if (attempt == _generation) _opening = false; }
	}

	internal void PollTransport()
	{
		if (_datagrams != null)
		{
			_datagrams.Poll();
			var status = _datagrams.GetStatus();
			if (status == PacketPeerDtls.Status.Connected) return;
			if (status == PacketPeerDtls.Status.Handshaking && Time.GetTicksMsec() <= _deadline) return;
			TransportError = status == PacketPeerDtls.Status.Handshaking ? "Handshake timed out." : status.ToString();
			Disconnect();
			return;
		}
		if (_peer == null) return;
		_peer.Poll();
		var state = _peer.GetReadyState();
		if (state == WebSocketPeer.State.Connecting && Time.GetTicksMsec() > _deadline)
		{
			TransportError = "Connection timed out.";
			Disconnect();
		}
		else if (state == WebSocketPeer.State.Closed)
		{
			TransportError = "Connection closed (" + _peer.GetCloseCode() + ").";
			Disconnect();
		}
	}

	[ScriptMethod]
	public bool SendPacket(string message)
	{
		if (!Open || message.Length == 0 || message.Length > PacketLimit || Encoding.UTF8.GetByteCount(message) > PacketLimit)
			return false;
		if (_datagrams != null) return _datagrams.PutPacket(Encoding.UTF8.GetBytes(message)) == Error.Ok;
		return _peer!.GetCurrentOutboundBufferedAmount() < 131072 && _peer.SendText(message) == Error.Ok;
	}

	[ScriptMethod]
	public string ReceivePacket()
	{
		if (!Open || PendingPackets == 0) return "";
		var bytes = Active!.GetPacket();
		return bytes.Length <= PacketLimit && (_peer == null || _peer.WasStringPacket()) ? Encoding.UTF8.GetString(bytes) : "";
	}

	[ScriptMethod]
	public void Disconnect()
	{
		_generation++;
		_opening = false;
		_datagrams?.DisconnectFromPeer();
		_datagrams?.Dispose();
		_datagrams = null;
		_udp?.Close();
		_udp?.Dispose();
		_udp = null;
		_peer?.Close();
		_peer?.Dispose();
		_peer = null;
	}

	internal void ShutdownTransport()
	{
		Disconnect();
		_endpoint = null;
	}
}
