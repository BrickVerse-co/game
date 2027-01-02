// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using BrickVerse.Attributes;
using BrickVerse.Datamodel.Resources;
using BrickVerse.Networking;
using BrickVerse.Schemas.API;
using BrickVerse.Scripting;
using BrickVerse.Shared;
using BrickVerse.Shared.Misc;
using BrickVerse.Utils;
using Godot;

namespace BrickVerse.Datamodel;

[Instantiable]
public sealed partial class BrickversianModel : CharacterModel
{
	private const double NetLookBlendUpdateInterval = 0.1;
	private double _lastNetUpdateTime = 0.0;

	private static readonly BoxShape3D _collisionBox = new() { Size = new(2f, 5.8f, 1f) };
	internal Node3D? CollisionPivot;
	internal CollisionShape3D? CollisionShape;
	private Physical? _oldPhyParent;

	internal MeshInstance3D HeadMeshInstance = null!;
	internal MeshInstance3D TorsoMeshInstance = null!;
	internal MeshInstance3D LeftArmMeshInstance = null!;
	internal MeshInstance3D RightArmMeshInstance = null!;
	internal MeshInstance3D LeftHandMeshInstance = null!;
	internal MeshInstance3D RightHandMeshInstance = null!;
	internal MeshInstance3D LeftLegMeshInstance = null!;
	internal MeshInstance3D RightLegMeshInstance = null!;
	internal Node3D Pivot = null!;

	private const float BlendSpeed = 5f;
	private const float LookBlendSpeed = 15f;
	private static readonly Color _defaultBodyColor = Colors.White;

	private const int ClothingWidth = 1024;
	private const int ClothingHeight = 1024;
	private const Image.Format ClothingFormat = Image.Format.Rgba8;
	private static readonly Rect2I _clothingRect = new(0, 0, ClothingWidth, ClothingHeight);

	private int _loadAppearanceCount = 0;

	internal Skeleton3D Skeleton = null!;
	internal AnimationTree AnimTree = null!;

	private static readonly Shader _headShader = GD.Load<Shader>(
		"res://resources/shaders/character/head.gdshader"
	);
	private static readonly Shader _limbShader = GD.Load<Shader>(
		"res://resources/shaders/character/limb.gdshader"
	);
	private static readonly Shader _transparentLimbShader = GD.Load<Shader>(
		"res://resources/shaders/character/limb_transparent.gdshader"
	);
	private static readonly Texture2D _defaultFace = GD.Load<Texture2D>(
		"res://assets/textures/client/character/DefaultFace.png"
	);
	private static readonly StringName _albedoParam = "albedo";
	private static readonly StringName _albedoTexParam = "albedo_texture";
	private static readonly StringName _faceTexParam = "face_texture";
	private static readonly StringName _faceEnabledParam = "face_enabled";
	private static readonly StringName _facePoseCorrectionParam = "face_pose_correction";
	private static bool _loggedMissingRagdollNode = false;

	private ImageAsset? _faceImage;
	private Color _headColor = _defaultBodyColor;
	private Color _torsoColor = _defaultBodyColor;
	private Color _leftArmColor = _defaultBodyColor;
	private Color _rightArmColor = _defaultBodyColor;
	private Color _leftLegColor = _defaultBodyColor;
	private Color _rightLegColor = _defaultBodyColor;

	private readonly ShaderMaterial _headMat = new() { Shader = _headShader };

	private readonly ShaderMaterial _torsoMat = new() { Shader = _limbShader };
	private readonly ShaderMaterial _leftArmMat = new() { Shader = _limbShader };
	private readonly ShaderMaterial _rightArmMat = new() { Shader = _limbShader };
	private readonly ShaderMaterial _leftHandMat = new() { Shader = _limbShader };
	private readonly ShaderMaterial _rightHandMat = new() { Shader = _limbShader };
	private readonly ShaderMaterial _leftLegMat = new() { Shader = _limbShader };
	private readonly ShaderMaterial _rightLegMat = new() { Shader = _limbShader };

	private readonly ShaderMaterial _transparentTorsoMat = new()
	{
		Shader = _transparentLimbShader,
	};
	private readonly ShaderMaterial _transparentLeftArmMat = new()
	{
		Shader = _transparentLimbShader,
	};
	private readonly ShaderMaterial _transparentRightArmMat = new()
	{
		Shader = _transparentLimbShader,
	};
	private readonly ShaderMaterial _transparentLeftHandMat = new()
	{
		Shader = _transparentLimbShader,
	};
	private readonly ShaderMaterial _transparentRightHandMat = new()
	{
		Shader = _transparentLimbShader,
	};
	private readonly ShaderMaterial _transparentLeftLegMat = new()
	{
		Shader = _transparentLimbShader,
	};
	private readonly ShaderMaterial _transparentRightLegMat = new()
	{
		Shader = _transparentLimbShader,
	};

	private PhysicalBoneSimulator3D? _ragdollBoneSim;
	private PhysicalBoneSimulator3D? _lastPhysicalBoneSim = null!;
	private readonly Dictionary<string, float> _blendTargets = [];
	private int _toBeLoadedCount = 0;
	private bool _faceLoaded = false;
	private float _lastLookBlendX = 0;
	private float _lastLookBlendY = 0;
	private bool _faceOverrided = false;
	private CharacterAnimHelper _helper = null!;
	private readonly Dictionary<CharacterAttachmentEnum, Dynamic> _attachmentEnumToDyn = [];
	private int _headBoneIndex = -1;
	private Transform3D _headRestTransform = Transform3D.Identity;
	private bool _updateClothDirty = false;

	public PhysicalBone3D? VelocityPhysicalBone;

	[Editable, ScriptProperty, Export, SyncVar]
	public Color HeadColor
	{
		get => _headColor;
		set
		{
			_headColor = value;
			HeadMeshInstance?.SetInstanceShaderParameter(_albedoParam, value);
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, SyncVar]
	public Color TorsoColor
	{
		get => _torsoColor;
		set
		{
			_torsoColor = value;
			if (TorsoMeshInstance != null)
				MeshSetAlbedo(TorsoMeshInstance, value);
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, SyncVar]
	public Color LeftArmColor
	{
		get => _leftArmColor;
		set
		{
			_leftArmColor = value;
			if (LeftArmMeshInstance != null)
				MeshSetAlbedo(LeftArmMeshInstance, value);
			if (LeftHandMeshInstance != null)
				MeshSetAlbedo(LeftHandMeshInstance, value);
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, SyncVar]
	public Color RightArmColor
	{
		get => _rightArmColor;
		set
		{
			_rightArmColor = value;
			if (RightArmMeshInstance != null)
				MeshSetAlbedo(RightArmMeshInstance, value);
			if (RightHandMeshInstance != null)
				MeshSetAlbedo(RightHandMeshInstance, value);
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, SyncVar]
	public Color LeftLegColor
	{
		get => _leftLegColor;
		set
		{
			_leftLegColor = value;
			if (LeftLegMeshInstance != null)
				MeshSetAlbedo(LeftLegMeshInstance, value);
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, SyncVar]
	public Color RightLegColor
	{
		get => _rightLegColor;
		set
		{
			_rightLegColor = value;
			if (RightLegMeshInstance != null)
				MeshSetAlbedo(RightLegMeshInstance, value);
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, NoSync, Attributes.Obsolete("Use FaceImage instead"), CloneIgnore]
	public string FaceID
	{
		get => (_faceImage is BVImageAsset polyImg) ? polyImg.ImageID : "0";
		set
		{
			if (value == "0")
			{
				FaceImage = New<BVImageAsset>();
				return;
			}
			BVImageAsset imgAsset = new();
			FaceImage = imgAsset;
			imgAsset.ImageID = value.ToString();
		}
	}

	[Editable, ScriptProperty, SyncVar]
	public ImageAsset? FaceImage
	{
		get => _faceImage;
		set
		{
			if (_faceImage == value)
				return;

			if (_faceImage is BVImageAsset { ImageID.Length: 0 })
			{
				_faceOverrided = false;
				_faceLoaded = true;
				_faceImage.LinkTo(this);
				SetFaceTexture(_defaultFace);
			}
			else if (_faceImage != null)
			{
				_faceImage.ResourceLoaded -= OnFaceLoaded;
				_faceImage.UnlinkFrom(this);
			}

			_faceImage = value;
			SetFaceTexture(null);

			if (_faceImage != null)
			{
				_faceOverrided = true;
				_faceLoaded = false;

				AddLoadCount();

				_faceImage.LinkTo(this);
				_faceImage.ResourceLoaded += OnFaceLoaded;

				if (_faceImage.IsResourceLoaded && _faceImage.Resource != null)
				{
					OnFaceLoaded(_faceImage.Resource);
				}
				else
				{
					_faceImage.QueueLoadResource();
				}
			}
			else
			{
				_faceOverrided = false;
				_faceLoaded = true;
				SetFaceTexture(_defaultFace);
			}

			OnPropertyChanged();
		}
	}

	[ScriptProperty]
	public bool Ragdolling { get; private set; } = false;

	[ScriptProperty]
	public Vector3 RagdollPosition =>
		VelocityPhysicalBone == null ? Vector3.Zero : VelocityPhysicalBone.GlobalPosition;

	[ScriptProperty]
	public Vector3 RagdollRotation =>
		VelocityPhysicalBone == null
			? Vector3.Zero
			: VelocityPhysicalBone.GlobalRotationDegrees.FlipEuler();

	// These two's not reliable yet, as it doesn't wait for mesh to load. TODO: Come back and fix
	public bool IsAvatarLoaded { get; private set; } = false;
	public event Action? AvatarLoaded;

	[ScriptProperty]
	public BVSignal RagdollStarted { get; private set; } = new();

	[ScriptProperty]
	public BVSignal RagdollStopped { get; private set; } = new();

	public override void Init()
	{
		_helper = new() { Name = "CharacterHelper", Target = this };
		Globals.Singleton.AddChild(_helper, true);

		Skeleton = GetRequiredNodeCompat<Skeleton3D>("Character/Poly/Skeleton3D");
		Skeleton.ShowRestOnly = false;
		_headBoneIndex = Skeleton.FindBone("Head_2");
		if (_headBoneIndex >= 0)
			_headRestTransform = Skeleton.GetBoneGlobalRest(_headBoneIndex);
		_ragdollBoneSim = GetNodeCompat<PhysicalBoneSimulator3D>(
			"Character/Poly/Skeleton3D/RagdollBone"
		);
		HeadMeshInstance = GetRequiredNodeCompat<MeshInstance3D>("Character/Poly/Skeleton3D/Head");
		TorsoMeshInstance = GetRequiredNodeCompat<MeshInstance3D>(
			"Character/Poly/Skeleton3D/Torso"
		);
		LeftArmMeshInstance = GetRequiredNodeCompat<MeshInstance3D>(
			"Character/Poly/Skeleton3D/LeftArm"
		);
		RightArmMeshInstance = GetRequiredNodeCompat<MeshInstance3D>(
			"Character/Poly/Skeleton3D/RightArm"
		);
		LeftHandMeshInstance = GetRequiredNodeCompat<MeshInstance3D>(
			"Character/Poly/Skeleton3D/LeftHand"
		);
		RightHandMeshInstance = GetRequiredNodeCompat<MeshInstance3D>(
			"Character/Poly/Skeleton3D/RightHand"
		);
		LeftLegMeshInstance = GetRequiredNodeCompat<MeshInstance3D>(
			"Character/Poly/Skeleton3D/LeftLeg"
		);
		RightLegMeshInstance = GetRequiredNodeCompat<MeshInstance3D>(
			"Character/Poly/Skeleton3D/RightLeg"
		);
		Pivot = GetRequiredNodeCompat<Node3D>("Character/Poly");

		if (_ragdollBoneSim == null)
		{
			if (!_loggedMissingRagdollNode)
			{
				_loggedMissingRagdollNode = true;
				BV.PrintErr(
					"Ragdoll simulator node not found. Ragdoll features will be unavailable for this model scene."
				);
			}
		}

		Pivot.Scale = NodeSize;

		HeadMeshInstance.MaterialOverride = _headMat;
		TorsoMeshInstance.MaterialOverride = _torsoMat;
		LeftArmMeshInstance.MaterialOverride = _leftArmMat;
		RightArmMeshInstance.MaterialOverride = _rightArmMat;
		LeftHandMeshInstance.MaterialOverride = _leftHandMat;
		RightHandMeshInstance.MaterialOverride = _rightHandMat;
		LeftLegMeshInstance.MaterialOverride = _leftLegMat;
		RightLegMeshInstance.MaterialOverride = _rightLegMat;

		AnimTree = GDNode.GetNode<AnimationTree>("AnimationTree");
		AnimTree.Active = true;

		FaceImage = New<BVImageAsset>();

		HeadColor = _headColor;
		TorsoColor = _torsoColor;
		LeftArmColor = _leftArmColor;
		RightArmColor = _rightArmColor;
		LeftLegColor = _leftLegColor;
		RightLegColor = _rightLegColor;

		EnsureClothing();

		base.Init();
		SetProcess(true);
	}

	private void EnsureClothing()
	{
		ReconcileDefaultClothing();
	}

	private Clothing[] ReconcileDefaultClothing()
	{
		Clothing[] clothings = GetChildrenOfClass<Clothing>()
			.Where(clothing => !clothing.IsDeleted)
			.ToArray();

		ReconcileDefaultClothingType(clothings, Clothing.ClothingType.Shirt, "DefaultShirt");
		ReconcileDefaultClothingType(clothings, Clothing.ClothingType.Pants, "DefaultPants");

		return GetChildrenOfClass<Clothing>().Where(clothing => !clothing.IsDeleted).ToArray();
	}

	private void ReconcileDefaultClothingType(
		Clothing[] clothings,
		Clothing.ClothingType type,
		string defaultName
	)
	{
		Clothing[] defaults = clothings
			.Where(clothing => clothing.Type == type && clothing.Name == defaultName)
			.ToArray();
		bool hasCustomClothing = clothings.Any(clothing =>
			clothing.Type == type && clothing.Name != defaultName
		);

		if (hasCustomClothing)
		{
			foreach (Clothing defaultClothing in defaults)
			{
				defaultClothing.Delete();
			}
			return;
		}

		if (defaults.Length > 0)
			return;

		Clothing fallback = New<Clothing>();
		fallback.Name = defaultName;
		fallback.Type = type;
		BVImageAsset asset = New<BVImageAsset>();
		asset.ImageID = "338444747976736768";
		fallback.Image = asset;
		fallback.Parent = this;
	}

	private T? GetNodeCompat<T>(params string[] paths)
		where T : Node
	{
		foreach (string path in paths)
		{
			T? node = GDNode.GetNodeOrNull<T>(path);
			if (node != null)
			{
				return node;
			}
		}

		return null;
	}

	private T GetRequiredNodeCompat<T>(params string[] paths)
		where T : Node
	{
		T? node = GetNodeCompat<T>(paths);
		if (node != null)
		{
			return node;
		}

		throw new InvalidOperationException(
			$"Missing required node {typeof(T).Name}. Tried paths: {string.Join(", ", paths)}"
		);
	}

	public override void PreDelete()
	{
		// Free helper
		_helper?.QueueFree();

		// Free materials
		_headMat.Dispose();

		_torsoMat.Dispose();
		_leftArmMat.Dispose();
		_rightArmMat.Dispose();
		_leftHandMat.Dispose();
		_rightHandMat.Dispose();
		_leftLegMat.Dispose();
		_rightLegMat.Dispose();

		_transparentTorsoMat.Dispose();
		_transparentLeftArmMat.Dispose();
		_transparentRightArmMat.Dispose();
		_transparentLeftHandMat.Dispose();
		_transparentRightHandMat.Dispose();
		_transparentLeftLegMat.Dispose();
		_transparentRightLegMat.Dispose();

		base.PreDelete();
	}

	public override Node CreateGDNode()
	{
		Node? scene = Globals.LoadNetworkedObjectScene(ClassName);
		scene ??= Globals.LoadNetworkedObjectScene("BrickversianModal");

		if (scene == null)
		{
			throw new InvalidOperationException(
				$"Unable to load character scene for {ClassName}. Tried scenes: {ClassName}.tscn, BrickversianModal.tscn"
			);
		}

		return scene;
	}

	public override void EnterTree()
	{
		if (Parent is Physical phy)
		{
			_oldPhyParent = phy;

			// Configure default collision shape for BrickversianModel
			CollisionPivot = new() { Scale = NodeSize };
			CollisionShape = new() { Shape = _collisionBox };
			Physical.SetRemoteLinkOffset(CollisionShape, new(0, 3f - 0.1f, 0));
			Physical.SetRemoteLinkTarget(CollisionShape, CollisionPivot);
			GDNode.AddChild(CollisionPivot);
			CollisionPivot.Position = new(0, -3f, 0);

			phy.GDNode.AddChild(CollisionShape);
			phy.AddCollisionShape(CollisionShape);
			phy.UpdateCollision();
		}
		base.EnterTree();
	}

	public override void ExitTree()
	{
		if (_oldPhyParent != null)
		{
			_oldPhyParent.RemoveCollisionShape(CollisionShape!);
			if (Node.IsInstanceValid(CollisionPivot))
			{
				CollisionPivot.QueueFree();
			}

			CollisionPivot = null;
			CollisionShape = null;
		}
		base.ExitTree();
	}

	public override async void Ready()
	{
		if (Root == null)
		{
			// Create default character on null root (eg. loading screens/mobile)
			Animator = New<Animator>();
			Animator.Name = "Animator";
			Animator.Parent = this;
		}

		Animator = await WaitChild<Animator>("Animator", 5);

		if (Animator == null)
			return;

		AnimTree.AdvanceExpressionBaseNode = _helper.GetPath();

		Animator.SetNetworkAuthority(NetworkAuthority);

		Animator.AnimationTree = AnimTree;
		Animator.AnimatorInit();
		Animator.ImportAnimationRaw("emote_dance", "Dance");
		Animator.ImportAnimationRaw("emote_helicopter", "Helicopter");
		Animator.ImportAnimationRaw("emote_sit", "Sit");
		Animator.ImportAnimationRaw("emote_dance2", "Dance2");

		Animator.ImportOneShotAnimationRaw("emote_wave", "Wave");
		Animator.ImportOneShotAnimationRaw("emote_point", "Point");
		Animator.ImportOneShotAnimationRaw("emote_disagree", "Disagree");
		Animator.ImportOneShotAnimationRaw("emote_agree", "Agree");
		Animator.ImportOneShotAnimationRaw("emote_scream", "Scream");
		Animator.ImportOneShotAnimationRaw("emote_disappointed", "Disappointed");

		/*
		Animator.ImportOneShotAnimationRaw("poly_welcome", "polytorian_2/welcome");
		Animator.ImportOneShotAnimationRaw("avataredit_pose1", "polytorian_2/pose1");
		Animator.ImportOneShotAnimationRaw("avataredit_pose2", "polytorian_2/pose2");
		Animator.ImportOneShotAnimationRaw("avataredit_pose3", "polytorian_2/pose3");
		*/

		Animator.ImportOneShotAnimationRaw("slash", "ToolSlash", true);
		Animator.ImportOneShotAnimationRaw("eat", "ToolEat", true);
		Animator.ImportOneShotAnimationRaw("drink", "ToolDrink", true);
	}

	internal override void OnNodeSizeChanged(Vector3 newSize)
	{
		Pivot?.Scale = newSize;
		CollisionPivot?.Scale = newSize;
		base.OnNodeSizeChanged(newSize);
	}

	public override void Process(double delta)
	{
		base.Process(delta);
		UpdateFacePoseCorrection();

		if (_updateClothDirty)
		{
			_updateClothDirty = false;
			UpdateClothMaterials();
		}

		foreach (KeyValuePair<string, float> kvp in _blendTargets)
		{
			string propName = kvp.Key;
			float target = kvp.Value;
			float current = (float)AnimTree.Get(propName);
			if (!float.IsFinite(current))
				current = 0f;

			float targetBlendSpeed = BlendSpeed;
			float newValue;

			if (propName.Contains("Look"))
			{
				targetBlendSpeed = LookBlendSpeed;

				newValue = Mathf.Lerp(
					current,
					target,
					MathUtils.ExpDecay((float)delta, targetBlendSpeed)
				);
			}
			else
			{
				newValue = Mathf.MoveToward(current, target, (float)delta * targetBlendSpeed);
			}

			AnimTree.Set(propName, newValue);
		}
	}

	private void UpdateFacePoseCorrection()
	{
		if (_headBoneIndex < 0 || !GodotObject.IsInstanceValid(Skeleton))
			return;

		Transform3D currentPose = Skeleton.GetBoneGlobalPose(_headBoneIndex);
		_headMat.SetShaderParameter(
			_facePoseCorrectionParam,
			_headRestTransform * currentPose.AffineInverse()
		);
	}

	private void UpdateClothMaterials()
	{
		// Serialized/networked clothing is parented after the character initializes.
		// Reconcile here so a real shirt or pants always replaces its temporary fallback.
		Clothing[] clothings = ReconcileDefaultClothing();

		// Explicit layer order:
		// Pants   = 1, bottom
		// Shirt   = 2
		// T-Shirt = 3, top
		ImageTexture? pantsTexture = BuildClothingComposite(clothings, Clothing.ClothingType.Pants);

		ImageTexture? shirtTexture = BuildClothingComposite(clothings, Clothing.ClothingType.Shirt);

		ImageTexture? torsoTexture = BuildClothingComposite(
			clothings,
			Clothing.ClothingType.Pants,
			Clothing.ClothingType.Shirt,
			Clothing.ClothingType.TShirt
		);

		Texture2D? previewShirt = _previewShirt;
		Texture2D? previewPants = _previewPants;
		if (previewShirt != null || previewPants != null)
		{
			Texture2D? torso = previewShirt ?? previewPants;
			SetClothingTexture(_torsoMat, _transparentTorsoMat, torso);
			SetClothingTexture(_leftArmMat, _transparentLeftArmMat, previewShirt);
			SetClothingTexture(_rightArmMat, _transparentRightArmMat, previewShirt);
			SetClothingTexture(_leftLegMat, _transparentLeftLegMat, previewPants);
			SetClothingTexture(_rightLegMat, _transparentRightLegMat, previewPants);
			SetClothingTexture(_leftHandMat, _transparentLeftHandMat, null);
			SetClothingTexture(_rightHandMat, _transparentRightHandMat, null);
			return;
		}

		// T-Shirt: front torso only.
		// Shirt: torso and arms, excluding hands.
		// Pants: torso and legs.
		SetClothingTexture(_torsoMat, _transparentTorsoMat, torsoTexture);
		SetClothingTexture(_leftArmMat, _transparentLeftArmMat, shirtTexture);
		SetClothingTexture(_rightArmMat, _transparentRightArmMat, shirtTexture);
		SetClothingTexture(_leftLegMat, _transparentLeftLegMat, pantsTexture);
		SetClothingTexture(_rightLegMat, _transparentRightLegMat, pantsTexture);

		// Hands never receive shirt textures.
		SetClothingTexture(_leftHandMat, _transparentLeftHandMat, null);
		SetClothingTexture(_rightHandMat, _transparentRightHandMat, null);
	}

	private static ImageTexture? BuildClothingComposite(
		Clothing[] clothings,
		params Clothing.ClothingType[] layers
	)
	{
		Image result = Image.CreateEmpty(ClothingWidth, ClothingHeight, false, ClothingFormat);

		bool hasTexture = false;

		foreach (Clothing.ClothingType layer in layers)
		{
			foreach (Clothing clothing in clothings)
			{
				if (clothing.Type != layer || clothing.ClothTexture == null)
					continue;

				Image image = clothing.ClothTexture.GetImage();
				image.Convert(ClothingFormat);
				image.Resize(ClothingWidth, ClothingHeight);

				result.BlendRect(image, _clothingRect, Vector2I.Zero);
				hasTexture = true;
			}
		}

		return hasTexture ? ImageTexture.CreateFromImage(result) : null;
	}

	private static void SetClothingTexture(
		ShaderMaterial opaqueMaterial,
		ShaderMaterial transparentMaterial,
		Texture2D? texture
	)
	{
		Variant textureValue = texture == null ? default : Variant.From(texture);
		opaqueMaterial.SetShaderParameter(_albedoTexParam, textureValue);
		transparentMaterial.SetShaderParameter(_albedoTexParam, textureValue);
	}

	private void SetFaceTexture(Texture2D? texture)
	{
		texture ??= _defaultFace;

		_headMat.SetShaderParameter(_faceTexParam, texture);
		_headMat.SetShaderParameter(_faceEnabledParam, true);
	}

	private void OnFaceLoaded(Resource resource)
	{
		if (resource is not Texture2D texture)
			return;

		SetFaceTexture(texture);

		if (!_faceLoaded)
		{
			_faceLoaded = true;
			AssetLoadCheckout();
		}
	}

	private void AddLoadCount()
	{
		IsAvatarLoaded = false;
		_toBeLoadedCount++;
	}

	private void AssetLoadCheckout()
	{
		_toBeLoadedCount--;
		if (_toBeLoadedCount < 0)
		{
			_toBeLoadedCount = 0;
		}
		if (!IsAvatarLoaded && _toBeLoadedCount == 0)
		{
			IsAvatarLoaded = true;
			AvatarLoaded?.Invoke();
		}
	}

	[ScriptMethod]
	public void StartRagdoll(Vector3? force = null)
	{
		force ??= Vector3.Zero;
		Rpc(nameof(NetStartRagdoll), force.Value);
	}

	[ScriptMethod]
	public void StopRagdoll()
	{
		Rpc(nameof(NetStopRagdoll));
	}

	[NetRpc(AuthorityMode.Authority, CallLocal = true, TransferMode = TransferMode.Reliable)]
	private void NetStartRagdoll(Vector3 force)
	{
		if (_ragdollBoneSim == null)
			return;

		if (_lastPhysicalBoneSim != null)
			return;

		// Mark the transition before creating physics nodes so duplicate network
		// delivery cannot create multiple simulators in the same frame.
		Ragdolling = true;

		// Need duplicates because Godot won't adapt the authored simulator dynamically.
		PhysicalBoneSimulator3D s = (PhysicalBoneSimulator3D)_ragdollBoneSim.Duplicate();
		Skeleton.AddChild(s);
		_lastPhysicalBoneSim = s;
		VelocityPhysicalBone = s.GetNodeOrNull<PhysicalBone3D>("Physical Bone UpperTorso");

		AnimTree.Active = false;
		s.Active = true;
		s.PhysicalBonesStartSimulation();

		if (VelocityPhysicalBone != null)
		{
			float gravityScale = Mathf.Max(Mathf.Abs(VelocityPhysicalBone.GravityScale), 0.001f);
			VelocityPhysicalBone.LinearVelocity = force / gravityScale;
		}
		RagdollStarted.Invoke();
	}

	[NetRpc(AuthorityMode.Authority, CallLocal = true, TransferMode = TransferMode.Reliable)]
	private void NetStopRagdoll()
	{
		if (_lastPhysicalBoneSim == null)
			return;

		_lastPhysicalBoneSim.PhysicalBonesStopSimulation();
		_lastPhysicalBoneSim.Active = false;
		_lastPhysicalBoneSim.QueueFree();
		_lastPhysicalBoneSim = null;
		VelocityPhysicalBone = null;
		Skeleton.ResetBonePoses();
		AnimTree.Active = true;

		Ragdolling = false;
		RagdollStopped.Invoke();
	}

	[ScriptMethod]
	public override Dynamic GetAttachment(CharacterAttachmentEnum attachmentEnum)
	{
		if (!_attachmentEnumToDyn.TryGetValue(attachmentEnum, out Dynamic? dyn))
		{
			Node3D a = GetNode3DAttachment(attachmentEnum);
			dyn = New<Dynamic>();
			dyn.OverrideGDNode(a);
			_attachmentEnumToDyn[attachmentEnum] = dyn;
		}

		return dyn;
	}

	public Node3D GetNode3DAttachment(CharacterAttachmentEnum attachmentEnum)
	{
		Node3D result = attachmentEnum switch
		{
			CharacterAttachmentEnum.Head => GetRequiredNodeCompat<Node3D>(
				"Character/Poly/Skeleton3D/O_Head/HeadAttachment",
				"Character/Poly/Skeleton3D/Head_2/HeadAttachment"
			),
			CharacterAttachmentEnum.UpperTorso => GetRequiredNodeCompat<Node3D>(
				"Character/Poly/Skeleton3D/O_UpperTorso/UpperTorsoAttachment",
				"Character/Poly/Skeleton3D/UpperTorso/UpperTorsoAttachment"
			),
			CharacterAttachmentEnum.LowerTorso => GetRequiredNodeCompat<Node3D>(
				"Character/Poly/Skeleton3D/O_LowerTorso/LowerTorsoAttachment",
				"Character/Poly/Skeleton3D/LowerTorso/LowerTorsoAttachment"
			),
			CharacterAttachmentEnum.ShoulderLeft => GetRequiredNodeCompat<Node3D>(
				"Character/Poly/Skeleton3D/O_UpperArm_L/ShoulderLeftAttachment",
				"Character/Poly/Skeleton3D/UpperArm_L/LeftShoulderAttachment"
			),
			CharacterAttachmentEnum.ShoulderRight => GetRequiredNodeCompat<Node3D>(
				"Character/Poly/Skeleton3D/O_UpperArm_R/RightShoulderAttachment",
				"Character/Poly/Skeleton3D/UpperArm_R/RightShoulderAttachment"
			),
			CharacterAttachmentEnum.ElbowLeft => GetRequiredNodeCompat<Node3D>(
				"Character/Poly/Skeleton3D/O_LowerArm_L/LeftElbowAttachment",
				"Character/Poly/Skeleton3D/LowerArm_L/LeftElbowAttachment"
			),
			CharacterAttachmentEnum.ElbowRight => GetRequiredNodeCompat<Node3D>(
				"Character/Poly/Skeleton3D/O_LowerArm_R/RightElbowAttachment",
				"Character/Poly/Skeleton3D/LowerArm_R/RightElbowAttachment"
			),
			CharacterAttachmentEnum.HandLeft => GetRequiredNodeCompat<Node3D>(
				"Character/Poly/Skeleton3D/O_Hand_L/LeftHandAttachment",
				"Character/Poly/Skeleton3D/Hand_L/LeftHandAttachment"
			),
			CharacterAttachmentEnum.HandRight => GetRequiredNodeCompat<Node3D>(
				"Character/Poly/Skeleton3D/O_Hand_R/RightHandAttachment",
				"Character/Poly/Skeleton3D/Hand_R/RightHandAttachment"
			),
			CharacterAttachmentEnum.LegLeft => GetRequiredNodeCompat<Node3D>(
				"Character/Poly/Skeleton3D/O_UpperLeg_L/LeftLegAttachment",
				"Character/Poly/Skeleton3D/UpperLeg_L/LeftLegAttachment"
			),
			CharacterAttachmentEnum.LegRight => GetRequiredNodeCompat<Node3D>(
				"Character/Poly/Skeleton3D/O_UpperLeg_R/RightLegAttachment",
				"Character/Poly/Skeleton3D/UpperLeg_R/RightLegAttachment"
			),
			CharacterAttachmentEnum.KneeLeft => GetRequiredNodeCompat<Node3D>(
				"Character/Poly/Skeleton3D/O_LowerLeg_L/LeftKneeAttachment",
				"Character/Poly/Skeleton3D/LowerLeg_L/LeftKneeAttachment"
			),
			CharacterAttachmentEnum.KneeRight => GetRequiredNodeCompat<Node3D>(
				"Character/Poly/Skeleton3D/O_LowerLeg_R/RightKneeAttachment",
				"Character/Poly/Skeleton3D/LowerLeg_R/RightKneeAttachment"
			),
			_ => throw new NotImplementedException(),
		};

		return result;
	}

	public override void RecvBlendValue(CharacterModelBlendEnum blendName, float blendValue)
	{
		if (!float.IsFinite(blendValue))
			return;
		string propName = "";
		switch (blendName)
		{
			case CharacterModelBlendEnum.Sitting:
				propName = "parameters/Sit/blend_amount";
				break;
			case CharacterModelBlendEnum.ToolHoldLeft:
				propName = "parameters/GearHold_L/blend_amount";
				break;
			case CharacterModelBlendEnum.ToolHoldRight:
				propName = "parameters/GearHold_R/blend_amount";
				break;
			case CharacterModelBlendEnum.LookX:
				propName = "parameters/LookXAdd/add_amount";
				break;
			case CharacterModelBlendEnum.LookY:
				propName = "parameters/LookYAdd/add_amount";
				break;
		}

		if (propName != "")
		{
			_blendTargets[propName] = blendValue;
		}
	}

	public override void RecvSpeedValue(float speedValue)
	{
		if (!float.IsFinite(speedValue))
			return;
		if (AnimTree == null)
			return;
		AnimTree.Set("parameters/TimeScale/scale", speedValue);
	}

	public override void ApplyCameraModifier(Camera camera)
	{
		Camera3D cam3D = camera.Camera3D;
		Transform3D camTransform = cam3D.GlobalTransform;
		Transform3D charTransform = GetGlobalTransform();

		Vector3 camForward = -camTransform.Basis.Z.Normalized();

		Vector3 localForward = charTransform.Basis.Inverse() * camForward;
		localForward = localForward.Normalized();

		float lookY = Mathf.Clamp(localForward.Y, -1f, 1f);
		float lookX = -localForward.X;

		if (lookX != _lastLookBlendX)
		{
			_lastLookBlendX = lookX;
		}

		if (lookY != _lastLookBlendY)
		{
			_lastLookBlendY = lookY;
		}

		NetRecvLookBlend(lookY, lookX);

		if (Time.GetTicksMsec() / 1000.0 >= _lastNetUpdateTime + NetLookBlendUpdateInterval)
		{
			_lastNetUpdateTime = Time.GetTicksMsec() / 1000.0;
			Rpc(nameof(NetRecvLookBlend), lookY, lookX);
		}
	}

	[NetRpc(AuthorityMode.Authority, TransferMode = TransferMode.UnreliableOrdered)]
	private void NetRecvLookBlend(float lookYBlend, float lookXBlend)
	{
		RecvBlendValue(CharacterModelBlendEnum.LookX, lookXBlend);
		RecvBlendValue(CharacterModelBlendEnum.LookY, lookYBlend);
	}

	[ScriptMethod]
	public void LoadAppearance(string userID, bool loadTool = true)
	{
		ClearAppearance();
		if (userID == "1")
		{
			ApplyClassicNoobAppearance();
			return;
		}
		_ = LoadAppearanceSafe(userID, loadTool);
	}

	internal void ApplyClassicNoobAppearance()
	{
		ClearAppearance();
		Color yellow = Color.FromHtml("F5CD30");
		HeadColor = yellow;
		LeftArmColor = yellow;
		RightArmColor = yellow;
		TorsoColor = Color.FromHtml("0D69AC");
		LeftLegColor = Color.FromHtml("4B974B");
		RightLegColor = Color.FromHtml("4B974B");
	}

	private async Task LoadAppearanceSafe(string userID, bool loadTool)
	{
		try
		{
			await InternalLoadAppearance(userID, loadTool);
		}
		catch (OperationCanceledException)
		{
			// A newer appearance request superseded this one.
		}
		catch (Exception exception)
		{
			BV.PrintErr("Failed to load appearance for user ", userID, ": ", exception);
		}
	}

	[ScriptMethod]
	public void ClearAppearance()
	{
		HeadColor = _defaultBodyColor;
		TorsoColor = _defaultBodyColor;
		LeftArmColor = _defaultBodyColor;
		RightArmColor = _defaultBodyColor;
		LeftLegColor = _defaultBodyColor;
		RightLegColor = _defaultBodyColor;
		FaceImage = New<BVImageAsset>();
		_faceOverrided = false;

		foreach (Instance item in GetChildren())
		{
			if (item is Accessory or Clothing)
			{
				item.Delete();
			}
		}
	}

	private void MeshSetAlbedo(GeometryInstance3D mesh, Color albedo)
	{
		(ShaderMaterial opaque, ShaderMaterial transparent) = mesh switch
		{
			_ when mesh == TorsoMeshInstance => (_torsoMat, _transparentTorsoMat),

			_ when mesh == LeftArmMeshInstance => (_leftArmMat, _transparentLeftArmMat),

			_ when mesh == RightArmMeshInstance => (_rightArmMat, _transparentRightArmMat),

			_ when mesh == LeftHandMeshInstance => (_leftHandMat, _transparentLeftHandMat),

			_ when mesh == RightHandMeshInstance => (_rightHandMat, _transparentRightHandMat),

			_ when mesh == LeftLegMeshInstance => (_leftLegMat, _transparentLeftLegMat),

			_ when mesh == RightLegMeshInstance => (_rightLegMat, _transparentRightLegMat),

			_ => throw new ArgumentOutOfRangeException(
				nameof(mesh),
				"Unknown character body mesh."
			),
		};

		mesh.MaterialOverride = albedo.A == 1f ? opaque : transparent;
		mesh.SetInstanceShaderParameter(_albedoParam, albedo);
	}

	private static Color MeshGetAlbedo(GeometryInstance3D mesh) =>
		(Color)mesh.GetInstanceShaderParameter(_albedoParam);

	internal async Task<AvatarLoadResponse> InternalLoadAppearance(
		string userID,
		bool loadTool = false,
		bool loadToolNpc = false
	)
	{
		_loadAppearanceCount++;

		// Prevent reloading
		int myCount = _loadAppearanceCount;

		APIAvatarResponse avatarData = await BVAPI.GetUserAvatarFromID(userID);
		/*BV.Print(
			$"Loading avatar for user {userID}: {JsonSerializer.Serialize(avatarData, new JsonSerializerOptions
			{
				WriteIndented = true
			})}"
		);*/

		if (myCount != _loadAppearanceCount)
			throw new OperationCanceledException("The avatar is cancelled");

		if (IsDeleted)
		{
			throw new OperationCanceledException("The avatar is deleted");
		}

		// Apply body color
		HeadColor = Color.FromString(avatarData.Colors.Head, _defaultBodyColor);
		TorsoColor = Color.FromString(avatarData.Colors.Torso, _defaultBodyColor);
		LeftArmColor = Color.FromString(avatarData.Colors.LeftArm, _defaultBodyColor);
		RightArmColor = Color.FromString(avatarData.Colors.RightArm, _defaultBodyColor);
		LeftLegColor = Color.FromString(avatarData.Colors.LeftLeg, _defaultBodyColor);
		RightLegColor = Color.FromString(avatarData.Colors.RightLeg, _defaultBodyColor);

		bool hasTool = false;

		// Load assets
		foreach (APIAvatarAsset asset in avatarData.Assets)
		{
			if (asset.Type is "shirt" or "pants")
			{
				if (string.IsNullOrWhiteSpace(asset.TextureID))
					continue;
				BVImageAsset txt = New<BVImageAsset>();
				txt.ImageID = asset.TextureID;
				Clothing c = New<Clothing>();
				c.Name = asset.Name;
				c.Type =
					asset.Type == "pants"
						? Clothing.ClothingType.Pants
						: Clothing.ClothingType.Shirt;
				c.Image = txt;
				c.Parent = this;
			}
			else if (asset.Type is "face" or "facemakeup")
			{
				if (_faceOverrided)
					continue;
				if (string.IsNullOrWhiteSpace(asset.TextureID))
					continue;
				BVImageAsset face = New<BVImageAsset>();
				face.ImageID = asset.TextureID;
				FaceImage = face;
			}
			else if (
				asset.Type
				is "hat"
					or "hair"
					or "faceaccessory"
					or "neckaccessory"
					or "frontaccessory"
					or "backaccessory"
					or "waistaccessory"
			)
			{
				try
				{
					Accessory? accessory =
						Root?.Insert != null
							? Root.Insert.CreateAccessory(
								asset.ID,
								asset.MeshID,
								asset.TextureID,
								asset.AccessoryType,
								asset.Name,
								asset.MeshPosition
							)
							: CreateStandalonePreviewAccessory(asset);
					if (myCount != _loadAppearanceCount)
					{
						accessory?.Delete();
						throw new OperationCanceledException("The avatar is cancelled");
					}
					if (IsDeleted)
					{
						accessory?.Delete();
						throw new OperationCanceledException("The avatar is deleted");
					}
					accessory?.Parent = this;
				}
				catch (Exception ex)
				{
					BV.PrintErr(ex);
				}
			}
			else if (asset.Type == "tool")
			{
				if (Parent is Player plr && loadTool)
				{
					hasTool = true;
					try
					{
						Tool? tool = await Root!.Insert.ToolAsync(asset.ID);
						if (myCount != _loadAppearanceCount)
						{
							tool?.Delete();
							throw new OperationCanceledException("The avatar is cancelled");
						}
						if (IsDeleted)
						{
							tool?.Delete();
							throw new OperationCanceledException("The avatar is deleted");
						}
						tool?.Parent = plr.Inventory;
					}
					catch (Exception ex)
					{
						BV.PrintErr(ex);
					}
				}
				else if (Parent is NPC npc && loadToolNpc)
				{
					hasTool = true;
					try
					{
						Tool? tool = await Root!.Insert.ToolAsync(asset.ID);
						if (myCount != _loadAppearanceCount)
						{
							tool?.Delete();
							throw new OperationCanceledException("The avatar is cancelled");
						}
						if (IsDeleted)
						{
							tool?.Delete();
							throw new OperationCanceledException("The avatar is deleted");
						}
						if (tool != null)
							npc.EquipTool(tool);
					}
					catch (Exception ex)
					{
						BV.PrintErr(ex);
					}
				}
			}
		}

		AssetLoadCheckout();

		return new() { HasTool = hasTool };
	}

	/// <summary>
	/// Builds an accessory without World services for account/avatar preview scenes.
	/// Signed marketplace URLs are registered before this is called, so the normal
	/// mesh and texture resources can still load without a world join token.
	/// </summary>
	private Accessory? CreateStandalonePreviewAccessory(APIAvatarAsset asset)
	{
		if (string.IsNullOrWhiteSpace(asset.MeshID))
			return null;

		BVMeshAsset meshAsset = New<BVMeshAsset>();
		meshAsset.AssetID = asset.MeshID;
		Accessory accessory = New<Accessory>(this);
		Mesh mesh = New<Mesh>(accessory);
		mesh.Asset = meshAsset;
		mesh.Size = Vector3.One;
		mesh.IncludeOffset = true;
		mesh.CanCollide = false;
		mesh.Anchored = true;
		mesh.Name = "Mesh";
		if (!string.IsNullOrWhiteSpace(asset.TextureID))
		{
			BVImageAsset texture = New<BVImageAsset>();
			texture.ImageID = asset.TextureID;
			mesh.Texture = texture;
		}

		accessory.Name = string.IsNullOrWhiteSpace(asset.Name)
			? $"Accessory_{asset.ID}"
			: asset.Name;
		accessory.Size = Vector3.One;
		accessory.TargetAttachment = MarketplaceRig.AttachmentFor(asset.AccessoryType ?? asset.Type);
		APIPosition3 position = asset.MeshPosition ?? new APIPosition3();
		mesh.LocalPosition = MarketplaceRig.ToLocal(
			new Vector3(position.X, position.Y, position.Z)
		);
		return accessory;
	}

	internal async Task WaitForAppearanceLoad()
	{
		if (FaceImage != null && !FaceImage.IsResourceLoaded)
		{
			await FaceImage.ResourceLoadedInternal.Wait();
		}

		Instance checkOn = this;

		// Check on NPC for loading tools
		if (Parent is NPC)
		{
			checkOn = Parent;
		}

		foreach (var item in checkOn.GetDescendants())
		{
			if (item is Mesh m)
			{
				if (m.Loading)
				{
					await m.Loaded.Wait();
				}
			}
			else if (item is Clothing c)
			{
				if (c.Image != null && !c.Image.IsResourceLoaded)
				{
					await c.Image.ResourceLoadedInternal.Wait();
				}
			}
		}
	}

	internal void QueueRenderCloth()
	{
		_updateClothDirty = true;
	}

	private Texture2D? _previewShirt;
	private Texture2D? _previewPants;

	/// <summary>Shows unpublished clothing or a face on a standalone preview rig.</summary>
	internal void SetPreviewTexture(string marketplaceType, Texture2D texture)
	{
		switch (marketplaceType)
		{
			case "Shirt":
				_previewShirt = texture;
				QueueRenderCloth();
				break;
			case "Pants":
				_previewPants = texture;
				QueueRenderCloth();
				break;
			default:
				_headMat.SetShaderParameter(_faceTexParam, texture);
				_headMat.SetShaderParameter(_faceEnabledParam, true);
				break;
		}
	}

	public void SetAnimationOverrideTo(bool to)
	{
		AnimTree.Active = !to;
	}

	internal struct AvatarLoadResponse()
	{
		public bool HasTool = false;
	}
}
