// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using BrickVerse.Attributes;
using BrickVerse.Client.UI;
using BrickVerse.Client.UI.Notification;
using BrickVerse.Client.WebAPI;
using BrickVerse.Providers.CapturePublish;
using BrickVerse.Shared;
using BrickVerse.Utils;
using Godot;

namespace BrickVerse.Datamodel.Services;

[Static("Capture")]
public sealed partial class CaptureService : Instance
{
	private const int CaptureCooldownSec = 3;
	private const string CaptureSoundPath = "res://assets/audio/built-in/capture.ogg";
	private const int ClipFramesPerSecond = 15;
	private const int ClipMaxSeconds = 90;

	private Vector2 _photoSizeLimit = new(2000, 2000);
	private bool _debounce = false;
	private double _clipFrameAccumulator;
	private DateTime _clipStartedAt;
	private int _clipFrameIndex;
	private string? _clipFrameFolder;
	private bool _clipEncoding;
	private AudioEffectRecord? _clipAudio;
	private string? _clipAudioBus;
	public string? LastClipGameId { get; private set; }

	public ImageTexture? CurrentPhoto = null;
	public string? CurrentPhotoPath = null;
	public string? CurrentClipPath { get; private set; }

	[ScriptProperty]
	public bool IsClipRecording { get; private set; }

	[ScriptProperty]
	public bool OnCooldown => _debounce;

	[Editable, ScriptProperty]
	public bool CanCapture { get; set; } = true;

	[ScriptProperty]
	public UIField? DefaultCaptureOverlay { get; set; } = null;

	[ScriptProperty]
	public Dynamic? SpectatorAttach { get; set; } = null;
	internal static ICapturePublisher? CapturePublisher { get; set; }

	private AudioStreamPlayer _shutterSound = null!;
	private Window? _cameraAttach;
	private Camera3D? _spectatorCam;

	public override void Init()
	{
		GDNode.AddChild(_shutterSound = new(), false, Node.InternalMode.Front);
		_shutterSound.Stream = GD.Load<AudioStream>(CaptureSoundPath);

		SetProcess(true);
		base.Init();
	}

	public override void EnterTree()
	{
		Root.Input.GodotInputEvent += OnInput;
		base.EnterTree();
	}

	public override void ExitTree()
	{
		if (IsClipRecording)
			StopClipRecording();
		Root?.Input?.GodotInputEvent -= OnInput;
		base.ExitTree();
	}

	public async void TakePhoto()
	{
		if (Root.Environment.CurrentCamera == null)
			return;
		_debounce = false;
		await TakePhotoAtDynamic(Root.Environment.CurrentCamera);
		// Override debounce
		_debounce = false;
		SaveCurrentPhoto();
	}

	public override void Process(double delta)
	{
		if (IsClipRecording)
		{
			_clipFrameAccumulator += delta;
			if (_clipFrameAccumulator >= 1d / ClipFramesPerSecond)
			{
				_clipFrameAccumulator %= 1d / ClipFramesPerSecond;
				CaptureClipFrame();
			}
			if ((DateTime.UtcNow - _clipStartedAt).TotalSeconds >= ClipMaxSeconds)
				StopClipRecording();
		}

		if (_spectatorCam == null || SpectatorAttach == null)
		{
			if (!IsClipRecording)
				SetProcess(false);
			return;
		}

		_spectatorCam.GlobalTransform = SpectatorAttach.GetGlobalTransform();
		base.Process(delta);
	}

	/// <summary>Starts a local, portrait-oriented Clip recording. Editing and publishing stay in the web Clip Studio.</summary>
	public void StartClipRecording()
	{
		if (IsClipRecording || _clipEncoding || !CanCapture)
			return;
		if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
		{
			NotifyClip("Clip recording is available on desktop.", "Recording unavailable");
			return;
		}
		string root = ProjectSettings.GlobalizePath("user://clip-recordings");
		_clipFrameFolder = Path.Combine(root, Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(_clipFrameFolder);
		_clipFrameAccumulator = 0;
		_clipFrameIndex = 0;
		_clipStartedAt = DateTime.UtcNow;
		CurrentClipPath = null;
		LastClipGameId = Root.UniverseID > 0 ? Root.UniverseID.ToString() : null;
		// Use the experience sound bus. Voice chat and the player's microphone are separate.
		_clipAudioBus = Root.SoundService?.BusName;
		if (_clipAudioBus != null)
		{
			int bus = AudioServer.GetBusIndex(_clipAudioBus);
			if (bus >= 0)
			{
				_clipAudio = new AudioEffectRecord();
				AudioServer.AddBusEffect(bus, _clipAudio);
				_clipAudio.SetRecordingActive(true);
			}
		}
		IsClipRecording = true;
		SetProcess(true);
		NotifyClip(
			"Recording a portrait Clip. Open the menu again to stop (90 seconds max).",
			"Clip recording started"
		);
	}

	public async void StopClipRecording()
	{
		if (!IsClipRecording)
			return;
		IsClipRecording = false;
		string? audioPath = FinishClipAudio();
		if (_clipFrameFolder == null || _clipFrameIndex == 0)
		{
			NotifyClip(
				"No frames were captured.",
				"Clip recording failed"
			);
			return;
		}

		string frameFolder = _clipFrameFolder;
		string videoFolder = Path.Combine(
			System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyVideos),
			"BrickVerse"
		);
		Directory.CreateDirectory(videoFolder);
		string outputPath = Path.Combine(
			videoFolder,
			$"BrickVerseClip-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.webm"
		);
		_clipEncoding = true;
		NotifyClip(
			"Preparing FFmpeg and encoding your recording…",
			"Finishing Clip"
		);
		try
		{
			string encoder = await ClipEncoderInstaller.EnsureAsync();
			(string Error, string Output) result = await Task.Run(() =>
				EncodeClipFrames(encoder, frameFolder, outputPath, audioPath)
			);
			if (!string.IsNullOrWhiteSpace(result.Error))
				throw new InvalidOperationException(result.Error);
			CurrentClipPath = outputPath;
			try
			{
				Directory.Delete(frameFolder, true);
			}
			catch (IOException) { }
			NotifyClip(
				"Your recording is ready. Open BrickVerse Clips to edit and publish it.",
				"Clip saved"
			);
			OS.ShellShowInFileManager(outputPath);
		}
		catch (Exception exception)
		{
			NotifyClip(
				$"{exception.Message} The captured frames remain at {frameFolder}.",
				"Could not encode Clip"
			);
			GD.PushError(exception);
		}
		finally { _clipEncoding = false; }
	}

	private string? FinishClipAudio()
	{
		if (_clipAudio == null)
			return null;
		var recorder = _clipAudio;
		_clipAudio = null;
		recorder.SetRecordingActive(false);
		int bus = _clipAudioBus == null ? -1 : AudioServer.GetBusIndex(_clipAudioBus);
		if (bus >= 0)
		{
			for (int i = 0; i < AudioServer.GetBusEffectCount(bus); i++)
			{
				if (AudioServer.GetBusEffect(bus, i) != recorder)
					continue;
				AudioServer.RemoveBusEffect(bus, i);
				break;
			}
		}
		var recording = recorder.GetRecording();
		if (recording == null || _clipFrameFolder == null)
			return null;
		string path = Path.Combine(_clipFrameFolder, "game-audio.wav");
		return recording.SaveToWav(path) == Error.Ok ? path : null;
	}

	private void NotifyClip(string message, string title)
	{
		var notifications = Root?.CoreUI?.CoreUI?.NotificationCenter;
		if (notifications != null)
			notifications.FireMessage(message, title);
		else
			GD.Print($"{title}: {message}");
	}

	private void CaptureClipFrame()
	{
		if (_clipFrameFolder == null)
			return;
		Image source = GDNode.GetViewport().GetTexture().GetImage();
		int cropWidth = Mathf.Min(source.GetWidth(), Mathf.RoundToInt(source.GetHeight() * 9f / 16f));
		int cropHeight = Mathf.Min(source.GetHeight(), Mathf.RoundToInt(source.GetWidth() * 16f / 9f));
		int cropX = Math.Max(0, (source.GetWidth() - cropWidth) / 2);
		int cropY = Math.Max(0, (source.GetHeight() - cropHeight) / 2);
		Image frame = source.GetRegion(new Rect2I(cropX, cropY, cropWidth, cropHeight));
		frame.Resize(720, 1280, Image.Interpolation.Lanczos);
		string path = Path.Combine(_clipFrameFolder, $"frame-{_clipFrameIndex:000000}.jpg");
		Error error = frame.SaveJpg(path, 0.82f);
		if (error == Error.Ok)
			_clipFrameIndex++;
		frame.Dispose();
		source.Dispose();
	}

	private static (string Error, string Output) EncodeClipFrames(string encoder, string frames, string output, string? audio)
	{
		Godot.Collections.Array processOutput = [];
		List<string> arguments =
		[
			"-y",
			"-framerate",
			ClipFramesPerSecond.ToString(),
			"-i",
			Path.Combine(frames, "frame-%06d.jpg"),
		];
		if (audio != null)
			arguments.AddRange(["-i", audio, "-c:a", "libopus", "-b:a", "96k", "-af", "apad", "-shortest"]);
		arguments.AddRange([
			"-c:v",
			"libvpx",
			"-deadline",
			"good",
			"-cpu-used",
			"5",
			"-b:v",
			"2400k",
			"-maxrate",
			"3400k",
			"-bufsize",
			"6800k",
			"-pix_fmt",
			"yuv420p",
			output,
		]);
		long code = OS.Execute(encoder, arguments.ToArray(), processOutput, readStderr: true);
		List<string> lines = [];
		foreach (Variant line in processOutput)
			lines.Add(line.AsString());
		string text = string.Join("\n", lines);
		return code == 0
			? ("", text)
			: ("FFmpeg could not encode the recording.", text);
	}

	public void OpenSpectatorView()
	{
		// Disallow spectator if not attached
		if (SpectatorAttach == null)
			return;

		if (_cameraAttach == null)
		{
			Window window = new();
			Camera3D cam = new();

			Camera3D activeCam = GDNode.GetViewport().GetCamera3D();

			cam.Fov = activeCam.Fov;
			cam.Projection = activeCam.Projection;

			window.Size = GDNode.GetWindow().Size / 2;
			window.Name = "Spectator View";

			window.AddChild(cam);
			GDNode.AddChild(window, @internal: Node.InternalMode.Back);
			_cameraAttach = window;
			_spectatorCam = cam;

			_cameraAttach.CloseRequested += CameraAttachClose;
		}

		_cameraAttach.PopupCentered();
		SetProcess(true);
	}

	private void CameraAttachClose()
	{
		_cameraAttach?.Visible = false;
		_cameraAttach?.QueueFree();
		_cameraAttach?.CloseRequested -= CameraAttachClose;
		_cameraAttach = null;
		_spectatorCam = null;
		SetProcess(false);
	}

	public void SaveCurrentPhoto()
	{
		if (CurrentPhoto == null)
			return;
		DateTime time = DateTime.Now;
		string formattedTime = time.ToString("yyyyMMdd-hhmmss");
		string filename = "BrickVerseScreenshot-" + formattedTime + ".png";
		string baseFolder = System
			.Environment.GetFolderPath(System.Environment.SpecialFolder.MyPictures)
			.PathJoin("BrickVerse");
		if (!DirAccess.DirExistsAbsolute(baseFolder))
		{
			DirAccess.MakeDirRecursiveAbsolute(baseFolder);
		}
		string photoPath = baseFolder.PathJoin(filename);
		CurrentPhotoPath = photoPath;
		CurrentPhoto.GetImage().SavePng(photoPath);
	}

	public async void UploadCurrentPhoto(string caption = "")
	{
		try
		{
			if (CurrentPhoto == null)
				return;
			if (!CanShareToFeed(out string unavailableReason))
				throw new InvalidOperationException(unavailableReason);
			if (CapturePublisher == null)
				throw new MissingComponentException("Missing capture publisher component");

			byte[] screenshotBytes = CurrentPhoto.GetImage().SavePngToBuffer();

			string gameName = !string.IsNullOrWhiteSpace(Root.UniverseName)
				? Root.UniverseName
				: (!string.IsNullOrWhiteSpace(Root.WorldName) ? Root.WorldName : "BrickVerse");
			string gameTag = Regex.Replace(gameName.Trim(), @"[^\p{L}\p{N}_]+", "_").Trim('_');
			string automaticCaption =
				$"Captured in #{(string.IsNullOrWhiteSpace(gameTag) ? "BrickVerse" : gameTag)} 🎮";
			string feedCaption = string.IsNullOrWhiteSpace(caption)
				? automaticCaption
				: $"{caption.Trim()}\n\n{automaticCaption}";
			await CapturePublisher.Publish(screenshotBytes, feedCaption, true);
			Root.CoreUI.CoreUI.NotificationCenter.FireMessage(
				"Your capture was posted to Feed.",
				"Moment shared"
			);
		}
		catch (Exception exception)
		{
			Root.CoreUI.CoreUI.NotificationCenter.FireMessage(
				exception.Message,
				"Could not share moment"
			);
			GD.PushError(exception);
		}
	}

	internal bool CanShareToFeed(out string unavailableReason)
	{
		if (!ClientAuthAPI.HasJoinToken)
		{
			unavailableReason =
				Root.Network?.IsProd == true
					? "This game session has no world join token. Rejoin the world before sharing to Feed."
					: "Sharing to Feed is unavailable in Creator play-tests because play-test clients do not receive a world join token. Join the published world to share captures.";
			return false;
		}
		if (CapturePublisher == null)
		{
			unavailableReason = "Sharing to Feed is unavailable in this session.";
			return false;
		}
		unavailableReason = "";
		return true;
	}

	public void ViewCurrentPhoto()
	{
		Root.CoreUI.CoreUI.CapturePreview.Open();
	}

	public void OpenCurrentPhotoFile()
	{
		if (CurrentPhotoPath == null)
			return;
		OS.ShellOpen(CurrentPhotoPath);
	}

	[ScriptMethod]
	public Task TakePhotoAtDynamic(Dynamic dyn, Vector2? photoSize = null, UIField? overlay = null)
	{
		return TakePhotoAt(dyn.Position, dyn.Rotation, photoSize, overlay);
	}

	[ScriptMethod]
	public async Task TakePhotoAt(
		Vector3 pos,
		Vector3 rot,
		Vector2? photoSize = null,
		UIField? overlay = null
	)
	{
		if (_debounce)
			throw new Exception("TakePhoto is on cooldown");
		if (!CanCapture)
		{
			Root.CoreUI.CoreUI.NotificationCenter.FireMessage("Capture is disabled at this time");
			return;
		}
		_debounce = true;
		PrePhotoTake();

		overlay ??= DefaultCaptureOverlay;

		CurrentPhotoPath = null;
		SubViewport subview = new();
		Node3D pivot = new();
		Camera3D cam = new();

		Camera3D activeCam = GDNode.GetViewport().GetCamera3D();

		cam.Fov = activeCam.Fov;
		cam.Projection = activeCam.Projection;

		pivot.AddChild(cam);
		subview.AddChild(pivot);
		GDNode.AddChild(subview, @internal: Node.InternalMode.Back);

		GUI? guiOverlay = null;

		if (overlay != null)
		{
			guiOverlay = New<GUI>();
			UIField clone = (UIField)overlay.Clone();
			clone.Visible = true;
			clone.Parent = guiOverlay;
			guiOverlay.Parent = this;

			// Wait one frame for all node control to init
			await Globals.Singleton.WaitFrame();

			// Override parent check for visible
			foreach (Instance des in guiOverlay.GetDescendants())
			{
				if (des is UIField field)
				{
					field.OverrideParentCheck = true;
					field.RecomputeVisible();
				}
			}

			guiOverlay.GDNode.Reparent(subview);
		}

		pivot.GlobalPosition = pos;
		pivot.GlobalRotationDegrees = rot;
		cam.RotationDegrees = new Vector3(0, 0, 0);
		if (photoSize != null && photoSize != Vector2.Zero && !(photoSize > _photoSizeLimit))
		{
			subview.Size = (Vector2I)photoSize;
		}
		else
		{
			subview.Size = Globals.Singleton.GetWindow().Size;
		}

		subview.RenderTargetClearMode = SubViewport.ClearMode.Once;
		subview.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;

		await Globals.Singleton.ToSignal(
			RenderingServer.Singleton,
			RenderingServer.SignalName.FramePostDraw
		);

		guiOverlay?.Delete();

		Image img = subview.GetTexture().GetImage();
		img.FixAlphaEdges();
		img.GenerateMipmaps();

		CurrentPhoto?.Dispose();
		CurrentPhoto = ImageTexture.CreateFromImage(img);

		subview.QueueFree();

		PostPhotoTaken();
	}

	private async void PostPhotoTaken()
	{
		Root.CoreUI.CoreUI.NotificationCenter.FireNotification(
			UINotification.NotificationType.Screenshot,
			new UIScreenshotNotification.ScreenshotNotifyPayload() { Icon = CurrentPhoto }
		);
		await Globals.Singleton.WaitAsync(CaptureCooldownSec);
		_debounce = false;
	}

	private void PrePhotoTake()
	{
		_shutterSound.Play();
	}

	public void OnInput(InputEvent @event)
	{
		if (@event.IsActionPressed("screenshot"))
		{
			TakePhoto();
		}
	}
}
