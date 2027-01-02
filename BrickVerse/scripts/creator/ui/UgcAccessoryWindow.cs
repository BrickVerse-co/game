// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.IO;
using BrickVerse.Creator.UI.Popups;
using BrickVerse.Datamodel;
using BrickVerse.Datamodel.Creator;
using BrickVerse.Shared;
using Godot;

namespace BrickVerse.Creator.UI;

/// <summary>Imports, fits, tests and publishes a 3D marketplace item.</summary>
internal sealed partial class UgcAccessoryWindow : Window
{
	// Limits enforced by the marketplace API, in mesh file units.
	private static readonly Vector3 MaxBounds = new(2.4f, 1.8f, 2.4f);
	private const float MaxLongestSide = 2.8f;
	private const int MaxTriangles = 10_000;
	private const float MaxOffset = 10;

	private static readonly string[] Types =
	[
		"Hat", "Hair", "FaceAccessory", "NeckAccessory", "FrontAccessory",
		"BackAccessory", "WaistAccessory", "Gear",
	];

	private static UgcAccessoryWindow? _active;

	private readonly record struct Surface(Godot.Collections.Array Arrays, Material? Material);

	private readonly List<Surface> _source = [];
	private readonly UgcPreview _preview = new();
	private readonly OptionButton _type = new();
	private readonly SpinBox[] _position = [Number(-MaxOffset, MaxOffset), Number(-MaxOffset, MaxOffset), Number(-MaxOffset, MaxOffset)];
	private readonly SpinBox[] _rotation = [Number(-180, 180, 1), Number(-180, 180, 1), Number(-180, 180, 1)];
	private readonly SpinBox _scale = Number(0.001, 1000, 0.001);
	private readonly CheckBox _center = new() { Text = "Center mesh origin", ButtonPressed = true };
	private readonly Label _stats = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart };
	private readonly Label _textureName = new() { Text = "Using the model's materials" };
	private UgcPublishForm _form = null!;
	private ArrayMesh? _mesh;
	private Image? _texture;
	private string _problem = "Import a mesh first.";

	public static void Open()
	{
		if (IsInstanceValid(_active))
		{
			_active!.GrabFocus();
			return;
		}

		_active = new UgcAccessoryWindow { Visible = false };
		CreatorService.Interface.AddChild(_active);
		_active.PopupCenteredClamped(new Vector2I(1180, 760));
	}

	public override void _Ready()
	{
		Title = "Publish 3D UGC";
		Theme = CreatorService.Interface.Theme;
		MinSize = new(900, 560);
		Transient = true;
		Exclusive = true;
		CloseRequested += QueueFree;
		TreeExiting += () => _active = null;

		var margin = new MarginContainer();
		AddChild(margin);
		margin.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		foreach (string edge in new[] { "left", "top", "right", "bottom" })
			margin.AddThemeConstantOverride("margin_" + edge, 12);
		var columns = new HBoxContainer();
		columns.AddThemeConstantOverride("separation", 12);
		margin.AddChild(columns);

		columns.AddChild(Column(BuildTools()));
		columns.AddChild(BuildViewport());
		_form = new UgcPublishForm { Build = BuildUpload };
		columns.AddChild(Column(_form));

		_preview.Dragged += Drag;
		UpdatePlacement();
	}

	private static ScrollContainer Column(Control content)
	{
		var scroll = new ScrollContainer
		{
			CustomMinimumSize = new(280, 0),
			HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
		};
		content.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
		scroll.AddChild(content);
		return scroll;
	}

	private VBoxContainer BuildTools()
	{
		var tools = new VBoxContainer();
		tools.AddThemeConstantOverride("separation", 8);
		AddButton(tools, "Import mesh...", () => ChooseFile(
			["*.glb,*.gltf,*.obj,*.fbx ; 3D models"], ImportMesh));
		AddButton(tools, "Choose texture...", () => ChooseFile(
			["*.png,*.jpg,*.jpeg,*.webp ; Images"], ImportTexture));
		tools.AddChild(_textureName);
		tools.AddChild(new Label { Text = "Item type" });
		foreach (string type in Types)
			_type.AddItem(type);
		tools.AddChild(_type);
		_type.ItemSelected += index =>
		{
			_form.ItemType = Types[index];
			SnapToAttachment();
		};

		tools.AddChild(new Label { Text = "Position (website units)" });
		AddAxes(tools, _position, UpdatePlacement);
		tools.AddChild(new Label { Text = "Rotation (degrees)" });
		AddAxes(tools, _rotation, Rebuild);
		tools.AddChild(new Label { Text = "Scale" });
		_scale.Value = 1;
		tools.AddChild(_scale);
		_scale.ValueChanged += _ => Rebuild();
		tools.AddChild(_center);
		_center.Toggled += _ => Rebuild();
		AddButton(tools, "Fit to size limits", FitToLimits);
		AddButton(tools, "Snap to attachment", SnapToAttachment);
		AddButton(tools, "Export fitted GLB...", ExportGlb);
		tools.AddChild(_stats);
		return tools;
	}

	private VBoxContainer BuildViewport()
	{
		var center = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		var views = new HBoxContainer();
		center.AddChild(views);
		AddButton(views, "Front", () => _preview.SetView(0));
		AddButton(views, "Back", () => _preview.SetView(180));
		AddButton(views, "Left", () => _preview.SetView(-90));
		AddButton(views, "Right", () => _preview.SetView(90));
		AddButton(views, "Top", () => _preview.SetView(0, -80));
		var animation = new OptionButton { TooltipText = "Test the fit while the avatar moves" };
		views.AddChild(animation);
		center.AddChild(_preview);
		center.AddChild(new Label
		{
			Text = "Drag to move the item · Right-drag to orbit · Wheel to zoom",
			HorizontalAlignment = HorizontalAlignment.Center,
		});

		animation.AddItem("Rest pose");
		foreach (string name in _preview.IsNodeReady() ? _preview.GetAnimations() : [])
			animation.AddItem(name);
		_preview.Ready += () =>
		{
			foreach (string name in _preview.GetAnimations())
				animation.AddItem(name);
		};
		animation.ItemSelected += index =>
			_preview.PlayAnimation(index == 0 ? "" : animation.GetItemText((int)index));
		return center;
	}

	private static SpinBox Number(double min, double max, double step = 0.01) =>
		new() { MinValue = min, MaxValue = max, Step = step };

	private static void AddAxes(Container parent, SpinBox[] boxes, Action changed)
	{
		for (int axis = 0; axis < 3; axis++)
		{
			boxes[axis].Prefix = "XYZ"[axis].ToString();
			parent.AddChild(boxes[axis]);
			boxes[axis].ValueChanged += _ => changed();
		}
	}

	private static void AddButton(Container parent, string text, Action action)
	{
		var button = new Button { Text = text };
		parent.AddChild(button);
		button.Pressed += action;
	}

	private Vector3 MeshPosition =>
		new((float)_position[0].Value, (float)_position[1].Value, (float)_position[2].Value);

	private BrickversianModel.CharacterAttachmentEnum Attachment =>
		MarketplaceRig.AttachmentFor(Types[_type.Selected]);

	private void UpdatePlacement() =>
		_preview.PlaceAccessory(MarketplaceRig.ToLocal(MeshPosition), Attachment);

	private void SetMeshPosition(Vector3 value)
	{
		for (int axis = 0; axis < 3; axis++)
			_position[axis].SetValueNoSignal(value[axis]);
		UpdatePlacement();
	}

	private void SnapToAttachment()
	{
		Vector3 local = _preview.AttachmentPosition(Attachment);
		// The head attachment is inside the head, so start headwear above it.
		if (Types[_type.Selected] is "Hat" or "Hair")
			local += Vector3.Up;
		SetMeshPosition(MarketplaceRig.FromLocal(local));
	}

	private void Drag(Vector3 delta) =>
		SetMeshPosition(MeshPosition + delta / Datamodel.Mesh.ImportedAssetScale);

	private void ChooseFile(string[] filters, Action<string> chosen, bool save = false)
	{
		var dialog = new FileDialog
		{
			Access = FileDialog.AccessEnum.Filesystem,
			FileMode = save ? FileDialog.FileModeEnum.SaveFile : FileDialog.FileModeEnum.OpenFile,
			UseNativeDialog = true,
			Transient = true,
			Exclusive = true,
			Filters = filters,
		};
		AddChild(dialog);
		dialog.FileSelected += path =>
		{
			dialog.QueueFree();
			try
			{
				chosen(path);
			}
			catch (Exception exception)
			{
				BV.PrintErr($"Could not process '{path}': {exception}");
				_stats.Text = exception.Message;
			}
		};
		dialog.Canceled += dialog.QueueFree;
		dialog.PopupCenteredRatio(0.75f);
	}

	private void ImportTexture(string path)
	{
		var image = new Image();
		if (image.Load(path) != Error.Ok || image.IsEmpty())
			throw new InvalidDataException("That image could not be read.");
		_texture = image;
		_textureName.Text = Path.GetFileName(path);
		Rebuild();
	}

	private void ImportMesh(string path)
	{
		List<Surface> surfaces = [];
		if (Path.GetExtension(path).Equals(".obj", StringComparison.OrdinalIgnoreCase))
		{
			ArrayMesh obj = WavefrontObjImporter.Import(path);
			Collect(obj, Transform3D.Identity, null, surfaces);
		}
		else
		{
			GltfDocument document = Path.GetExtension(path).Equals(".fbx", StringComparison.OrdinalIgnoreCase)
				? new FbxDocument()
				: new GltfDocument();
			GltfState state = document is FbxDocument ? new FbxState() : new GltfState();
			Error error = document.AppendFromFile(path, state);
			if (error != Error.Ok)
				throw new InvalidDataException($"The model could not be imported ({error}).");
			Node scene = document.GenerateScene(state)
				?? throw new InvalidDataException("The model did not contain a scene.");
			Collect(scene, Transform3D.Identity, surfaces);
			scene.Free();
		}
		if (surfaces.Count == 0)
			throw new InvalidDataException("No mesh surfaces were found in that model.");

		_source.Clear();
		_source.AddRange(surfaces);
		foreach (SpinBox box in _rotation)
			box.SetValueNoSignal(0);
		_scale.SetValueNoSignal(1);
		Rebuild();
		SnapToAttachment();
	}

	private static void Collect(Node node, Transform3D parent, List<Surface> into)
	{
		Transform3D transform = node is Node3D spatial ? parent * spatial.Transform : parent;
		if (node is MeshInstance3D { Mesh: not null } instance)
			Collect(instance.Mesh, transform, instance, into);
		else if (node is ImporterMeshInstance3D { Mesh: not null } imported)
			Collect(imported.Mesh.GetMesh(), transform, null, into);
		foreach (Node child in node.GetChildren())
			Collect(child, transform, into);
	}

	private static void Collect(Godot.Mesh mesh, Transform3D transform, MeshInstance3D? instance, List<Surface> into)
	{
		for (int index = 0; index < mesh.GetSurfaceCount(); index++)
		{
			Godot.Collections.Array arrays = mesh.SurfaceGetArrays(index);
			Transform(arrays, transform);
			into.Add(new(arrays, instance?.GetSurfaceOverrideMaterial(index) ?? mesh.SurfaceGetMaterial(index)));
		}
	}

	private static void Transform(Godot.Collections.Array arrays, Transform3D transform)
	{
		Vector3[] vertices = arrays[(int)Godot.Mesh.ArrayType.Vertex].AsVector3Array();
		for (int i = 0; i < vertices.Length; i++)
			vertices[i] = transform * vertices[i];
		arrays[(int)Godot.Mesh.ArrayType.Vertex] = vertices;

		Variant normalData = arrays[(int)Godot.Mesh.ArrayType.Normal];
		if (normalData.VariantType == Variant.Type.PackedVector3Array)
		{
			Vector3[] normals = normalData.AsVector3Array();
			Basis basis = transform.Basis.Inverse().Transposed();
			for (int i = 0; i < normals.Length; i++)
				normals[i] = (basis * normals[i]).Normalized();
			arrays[(int)Godot.Mesh.ArrayType.Normal] = normals;
		}

		Variant tangentData = arrays[(int)Godot.Mesh.ArrayType.Tangent];
		if (tangentData.VariantType == Variant.Type.PackedFloat32Array)
		{
			float[] tangents = tangentData.AsFloat32Array();
			for (int i = 0; i + 3 < tangents.Length; i += 4)
			{
				Vector3 tangent = (transform.Basis * new Vector3(tangents[i], tangents[i + 1], tangents[i + 2])).Normalized();
				(tangents[i], tangents[i + 1], tangents[i + 2]) = (tangent.X, tangent.Y, tangent.Z);
			}
			arrays[(int)Godot.Mesh.ArrayType.Tangent] = tangents;
		}
	}

	private Basis RotationBasis => Basis.FromEuler(new Vector3(
		Mathf.DegToRad((float)_rotation[0].Value),
		Mathf.DegToRad((float)_rotation[1].Value),
		Mathf.DegToRad((float)_rotation[2].Value)));

	/// <summary>Bakes rotation, scale and centring into the vertices, since the site stores only position.</summary>
	private ArrayMesh Bake(float scale)
	{
		Basis basis = RotationBasis.Scaled(Vector3.One * scale);
		var transform = new Transform3D(basis, Vector3.Zero);
		if (_center.ButtonPressed)
		{
			Aabb? bounds = null;
			foreach (Surface surface in _source)
				foreach (Vector3 vertex in surface.Arrays[(int)Godot.Mesh.ArrayType.Vertex].AsVector3Array())
				{
					Vector3 point = basis * vertex;
					bounds = bounds?.Expand(point) ?? new Aabb(point, Vector3.Zero);
				}
			transform.Origin = -(bounds?.GetCenter() ?? Vector3.Zero);
		}

		var mesh = new ArrayMesh();
		foreach (Surface surface in _source)
		{
			Godot.Collections.Array arrays = surface.Arrays.Duplicate();
			Transform(arrays, transform);
			mesh.AddSurfaceFromArrays(Godot.Mesh.PrimitiveType.Triangles, arrays);
			if (surface.Material != null)
				mesh.SurfaceSetMaterial(mesh.GetSurfaceCount() - 1, surface.Material);
		}
		return mesh;
	}

	private void Rebuild()
	{
		if (_source.Count == 0)
			return;
		_mesh = Bake((float)_scale.Value);

		var instance = new MeshInstance3D { Mesh = _mesh };
		if (_texture != null)
			instance.MaterialOverride = new StandardMaterial3D
			{
				AlbedoTexture = ImageTexture.CreateFromImage(_texture),
				Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor,
			};
		_preview.SetAccessory(instance);
		Validate();
	}

	private void Validate()
	{
		Vector3 size = _mesh!.GetAabb().Size;
		int triangles = _mesh.GetFaces().Length / 3;
		float longest = Math.Max(size.X, Math.Max(size.Y, size.Z));

		List<string> problems = [];
		if (size.X > MaxBounds.X || size.Y > MaxBounds.Y || size.Z > MaxBounds.Z || longest > MaxLongestSide)
			problems.Add($"Too large (max {MaxBounds.X} × {MaxBounds.Y} × {MaxBounds.Z}).");
		if (triangles > MaxTriangles)
			problems.Add($"Too many triangles (max {MaxTriangles:N0}).");
		_problem = string.Join(" ", problems);
		_stats.Text = $"Size {size.X:0.00} × {size.Y:0.00} × {size.Z:0.00}\n{triangles:N0} triangles\n"
			+ (_problem.Length == 0 ? "✓ Ready to publish" : _problem);
	}

	private void FitToLimits()
	{
		if (_source.Count == 0)
			return;
		Vector3 size = Bake(1).GetAabb().Size;
		float factor = MaxLongestSide / Math.Max(0.0001f, Math.Max(size.X, Math.Max(size.Y, size.Z)));
		for (int axis = 0; axis < 3; axis++)
			factor = Math.Min(factor, MaxBounds[axis] / Math.Max(0.0001f, size[axis]));
		// Round down to the control's step so the result never exceeds a limit.
		_scale.Value = Math.Floor(Math.Min(factor, (float)_scale.Value) * 1000) / 1000;
		Rebuild();
	}

	private byte[] BuildGlb()
	{
		var root = new Node3D { Name = "Accessory" };
		var instance = new MeshInstance3D { Name = "Mesh", Mesh = _mesh };
		root.AddChild(instance);
		instance.Owner = root;
		var document = new GltfDocument();
		var state = new GltfState();
		Error error = document.AppendFromScene(root, state);
		byte[] bytes = error == Error.Ok ? document.GenerateBuffer(state) : [];
		root.Free();
		if (bytes.Length == 0)
			throw new InvalidOperationException("The mesh could not be exported as GLB.");
		return bytes;
	}

	private void ExportGlb()
	{
		if (_mesh == null)
			return;
		ChooseFile(["*.glb ; Binary glTF"], path => File.WriteAllBytes(path, BuildGlb()), true);
	}

	private UgcUpload BuildUpload()
	{
		if (_mesh == null || _problem.Length > 0)
			throw new InvalidOperationException(_problem);
		Vector3 position = MeshPosition;
		if (Math.Abs(position.X) > MaxOffset || Math.Abs(position.Y) > MaxOffset || Math.Abs(position.Z) > MaxOffset)
			throw new InvalidOperationException($"Position must stay within ±{MaxOffset}.");
		return new UgcUpload(_texture?.SavePngToBuffer(), BuildGlb(), position);
	}
}
