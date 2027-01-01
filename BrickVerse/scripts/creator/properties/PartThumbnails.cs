// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.Collections.Generic;
using BrickVerse.Shared;
using Godot;

namespace BrickVerse.Creator.Properties;

// Render each class preview once, sharing the same texture across inspector rebuilds.
internal static class PartThumbnails
{
	private static readonly Dictionary<(bool, string), ImageTexture> Cache = new();
	private static readonly Queue<(bool Material, string Name, ImageTexture Texture)> Pending = new();
	private static bool _drawing;

	public static Texture2D Get(Control owner, bool material, string name)
	{
		if (Cache.TryGetValue((material, name), out var cached)) return cached;
		var image = Image.CreateEmpty(28, 28, false, Image.Format.Rgba8);
		var texture = ImageTexture.CreateFromImage(image);
		Cache[(material, name)] = texture;
		Pending.Enqueue((material, name, texture));
		if (!_drawing)
		{
			_drawing = true;
			var root = owner.GetTree().Root;
			Callable.From(() => Render(root)).CallDeferred();
		}
		return texture;
	}

	private static async void Render(Window root)
	{
		var viewport = new SubViewport
		{
			Size = new(84, 84), TransparentBg = true, OwnWorld3D = true,
			RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
		};
		try
		{
			root.AddChild(viewport);
			var model = new MeshInstance3D();
			viewport.AddChild(model);
			var camera = new Camera3D { Projection = Camera3D.ProjectionType.Orthogonal, Position = new(3, 2, 4) };
			viewport.AddChild(camera);
			camera.LookAt(Vector3.Zero);
			viewport.AddChild(new DirectionalLight3D { RotationDegrees = new(-40, -32, 0), LightEnergy = 1.45f });
			viewport.AddChild(new DirectionalLight3D { RotationDegrees = new(15, 110, 0), LightEnergy = 0.56f });
			var ball = new SphereMesh();
			var neutral = new StandardMaterial3D { AlbedoColor = new Color("B8C9E2") };
			while (Pending.TryDequeue(out var job))
			{
				try
				{
					model.Mesh = job.Material ? ball : Globals.LoadShape(job.Name).Item1;
					model.MaterialOverride = job.Material
						? Globals.LoadMaterial(Enum.Parse<Datamodel.Part.PartMaterialEnum>(job.Name), 1)
						: neutral;
					var bounds = model.Mesh.GetAabb();
					model.Position = -bounds.GetCenter();
					camera.Size = job.Material ? 1.1f : bounds.Size.Length() * 0.98f;
					viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
					await root.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
					if (!GodotObject.IsInstanceValid(viewport) || !viewport.IsInsideTree()) return;
					var image = viewport.GetTexture().GetImage();
					image.Resize(28, 28, Image.Interpolation.Lanczos);
					job.Texture.Update(image);
				}
				catch (Exception error) { GD.PushWarning($"Preview for {job.Name}: {error.Message}"); }
			}
		}
		finally
		{
			if (GodotObject.IsInstanceValid(viewport)) viewport.QueueFree();
			_drawing = false;
		}
	}
}
