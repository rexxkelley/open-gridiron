extends SceneTree

const DURATIONS := {
	"TackleWrap": 0.8, "TackleDive": 1.0, "Stumble": 0.7, "BrokenTackle": 0.8,
	"FallForward": 0.75, "Grounded": 1.2, "GetUp": 1.3, "OLStance": 1.0,
	"DLStance": 1.0, "BlockEngage": 0.6, "BlockDrive": 0.8, "BullRush": 0.8,
	"BullRushDrive": 0.8, "BlockShed": 0.7, "CatchElevated": 0.9, "PassBreakup": 0.8, "CarryProtect": 0.8,
	"WrapDriveFinish": 0.85, "WrapDrivenDown": 0.85, "WrapDrivenDownRight": 0.85,
	"TackleDrive": 0.8, "TackleMiss": 34.0 / 60.0,
	"CarrierJukeLeft": 0.4, "CarrierJukeRight": 0.4, "CarrierSpinLeft": 0.5, "CarrierSpinRight": 0.5,
	"CarrierStiffArm": 0.6, "CarrierTruck": 0.45, "CarrierDive": 34.0 / 60.0,
	"CarrierSlide": 0.5, "CarrierSlideDown": 1.0,
	"WRStance": 2.0, "RBStance": 2.4, "TEStance": 2.0, "LBStance": 1.8, "DBStance": 1.6, "SafetyStance": 3.0,
	"KickerReady": 2.5, "PunterReady": 2.0, "HolderKneel": 2.0, "HolderPlace": 1.4, "SnapperStance": 2.0,
	"LongSnap": 0.7, "CelebrateScore": 2.3, "CelebrateTeam": 1.8, "Dejected": 3.0,
}
const LOOPS := ["Grounded", "OLStance", "DLStance", "CarryProtect", "BlockDrive", "BullRushDrive", "CarrierSlideDown",
	"WRStance", "RBStance", "TEStance", "LBStance", "DBStance", "SafetyStance", "KickerReady", "PunterReady",
	"HolderKneel", "SnapperStance", "Dejected"]

var failures: int


func _initialize() -> void:
	call_deferred("run")


func require(condition: bool, description: String) -> void:
	if not condition:
		failures += 1
		push_error(description)


func pose_height(skeleton: Skeleton3D, joint: String) -> float:
	return skeleton.get_bone_global_pose(skeleton.find_bone(joint)).origin.y


func check_player() -> void:
	var packed := load("res://player-contact.glb") as PackedScene
	if packed == null:
		push_error("player-contact.glb did not import")
		failures += 1
		return
	var model := packed.instantiate() as Node3D
	root.add_child(model)
	var skeletons := model.find_children("*", "Skeleton3D")
	var players := model.find_children("*", "AnimationPlayer")
	var meshes := model.find_children("*", "MeshInstance3D")
	if skeletons.size() != 1 or players.size() != 1 or meshes.size() != 1:
		push_error("Expected one skeleton, animation player and mesh")
		failures += 1
		return
	var skeleton := skeletons[0] as Skeleton3D
	var player := players[0] as AnimationPlayer
	var mesh := meshes[0] as MeshInstance3D
	require(mesh.skin != null and mesh.skin.get_bind_count() == 19, "One 19-joint skin")
	var joints: Array[String] = ["Root", "Pelvis", "Chest", "Head", "HelmetSocket"]
	for side in [".L", ".R"]:
		for joint in ["UpperArm", "Forearm", "Thigh", "Shin", "Foot", "HandSocket", "ShoulderSocket"]:
			joints.append(joint + side)
	for joint in joints:
		require(skeleton.find_bone(joint) >= 0, "Joint " + joint)
	var parents := {"Root": "", "Pelvis": "Root", "Chest": "Pelvis", "Head": "Chest",
			"HelmetSocket": "Head"}
	for side in [".L", ".R"]:
		parents["UpperArm" + side] = "Chest"
		parents["Forearm" + side] = "UpperArm" + side
		parents["HandSocket" + side] = "Forearm" + side
		parents["ShoulderSocket" + side] = "UpperArm" + side
		parents["Thigh" + side] = "Pelvis"
		parents["Shin" + side] = "Thigh" + side
		parents["Foot" + side] = "Shin" + side
	for joint: String in parents:
		var actual := skeleton.get_bone_parent(skeleton.find_bone(joint))
		var expected := -1 if parents[joint] == "" else skeleton.find_bone(parents[joint])
		require(actual == expected, "M1 parent of " + joint)
	if failures > 0:
		return
	var bounds := mesh.global_transform * mesh.get_aabb()
	print("M3 rest bounds ", bounds)
	require(absf(bounds.position.y) < 0.00001 and absf(bounds.end.y - 1.912) < 0.015,
			"Grounded meter-scale M1 rest bounds")
	var materials: Array[String] = []
	for index in mesh.mesh.get_surface_count():
		var material := mesh.get_active_material(index) as StandardMaterial3D
		materials.append(material.resource_name)
		if material.resource_name in ["Jersey", "JerseyTrim", "Pants"]:
			require(material.normal_enabled and material.normal_texture != null,
					"Embedded fabric normal map on " + material.resource_name)
	require(materials.size() == 8 and "Helmet" in materials and "Jersey" in materials,
			"Eight M1 material surfaces include Jersey and Helmet")
	require(player.get_animation_list().size() == DURATIONS.size(),
			"All contact clips imported")
	var root_index := skeleton.find_bone("Root")
	var hand_index := skeleton.find_bone("HandSocket.R")
	var left_index := skeleton.find_bone("HandSocket.L")
	var pelvis_index := skeleton.find_bone("Pelvis")
	var wrap_impact_height := 0.0
	for name: String in DURATIONS:
		require(player.has_animation(name), "Imported clip " + name)
		if not player.has_animation(name):
			continue
		var clip := player.get_animation(name)
		require(absf(clip.length - DURATIONS[name]) < 0.001, "Duration " + name)
		player.play(name)
		player.advance(0.0)
		var socket_first := skeleton.get_bone_pose(hand_index)
		var root_drift := 0.0
		var socket_drift := 0.0
		var min_hand := INF
		var max_hand := -INF
		var min_left := INF
		var max_pelvis := -INF
		for sample in range(roundi(clip.length * 120.0) + 1):
			player.seek(sample / 120.0, true)
			var root_pose := skeleton.get_bone_global_pose(root_index)
			root_drift = maxf(root_drift, root_pose.origin.length())
			require(root_pose.basis.is_equal_approx(skeleton.get_bone_rest(root_index).basis),
					"Stationary root orientation " + name)
			socket_drift = maxf(socket_drift,
					(skeleton.get_bone_pose(hand_index).origin - socket_first.origin).length())
			require(skeleton.get_bone_pose(hand_index).basis.is_equal_approx(socket_first.basis),
					"Stable right hand socket " + name)
			min_hand = minf(min_hand, pose_height(skeleton, "HandSocket.R"))
			max_hand = maxf(max_hand, pose_height(skeleton, "HandSocket.R"))
			min_left = minf(min_left, pose_height(skeleton, "HandSocket.L"))
			max_pelvis = maxf(max_pelvis, pose_height(skeleton, "Pelvis"))
		require(root_drift < 0.00001, "Stationary root translation " + name)
		require(socket_drift < 0.00001, "Stable right hand socket translation " + name)
		if name in LOOPS:
			player.seek(0.0, true)
			var first := skeleton.get_bone_global_pose(hand_index)
			var first_pelvis := skeleton.get_bone_global_pose(pelvis_index)
			player.seek(clip.length, true)
			require(first.is_equal_approx(skeleton.get_bone_global_pose(hand_index)),
					"Hand cycle endpoint continuity " + name)
			require(first_pelvis.is_equal_approx(skeleton.get_bone_global_pose(pelvis_index)),
					"Pelvis cycle endpoint continuity " + name)
		if name == "TackleWrap":
			player.seek(0.25, true)
			var right_wrist := skeleton.get_bone_global_pose(hand_index).origin
			var left_wrist := skeleton.get_bone_global_pose(left_index).origin
			require(right_wrist.distance_to(Vector3(-0.095, 1.02, 0.51)) < 0.02 and
					left_wrist.distance_to(Vector3(0.095, 1.02, 0.51)) < 0.02,
					"Wrap closes both wrists around the authored waist-height impact anchors")
			wrap_impact_height = pose_height(skeleton, "Pelvis")
		if name == "TackleDrive":
			player.seek(0.25, true)
			require(pose_height(skeleton, "Pelvis") < wrap_impact_height - 0.05,
					"Power-wrap impact drives from a lower pad level")
		if name == "CarrierSlideDown":
			require(max_pelvis < 0.25, "The settled slide stays against the turf")
		if name == "TackleDive":
			player.seek(0.9, true)
			require(pose_height(skeleton, "Pelvis") < 0.45, "Dive settles near the ground")
		if name == "FallForward":
			player.seek(clip.length - 0.001, true)
			require(pose_height(skeleton, "Pelvis") < 0.4, "Fall ends grounded")
		if name == "Grounded":
			require(max_pelvis < 0.4, "Grounded pelvis stays near the floor")
		if name == "GetUp":
			require(min_hand < 0.3, "Get-up pushes from the floor")
			player.seek(clip.length - 0.001, true)
			require(pose_height(skeleton, "Pelvis") > 0.8, "Get-up ends standing")
		if name == "OLStance":
			require(max_pelvis < 0.9, "OL stance is crouched")
		if name == "DLStance":
			require(max_pelvis < 0.8, "DL stance is lower than the OL stance")
		if name == "CatchElevated":
			require(max_hand > 1.9, "Elevated catch reaches above two metres")
		if name == "PassBreakup":
			require(max_hand > 1.7, "Pass breakup reaches above the helmet")
		if name == "TEStance":
			require(min_hand < 0.35 and max_pelvis < 0.7, "Tight end is in a three-point stance")
		if name == "RBStance":
			require(max_hand < 0.75 and max_pelvis < 0.85, "Back rests both hands on the thighs")
		if name in ["WRStance", "LBStance", "DBStance", "SafetyStance"]:
			require(max_pelvis < 0.9, name + " is a loaded two-point stance")
		if name in ["HolderKneel", "HolderPlace"]:
			require(max_pelvis < 0.6, name + " stays down on one knee")
		if name == "SnapperStance":
			require(min_hand < 0.4, "Snapper has both hands on the ball")
		if name == "CelebrateScore":
			require(max_pelvis > 1.1 and max_hand > 1.9, "Scorer leaps with the ball overhead")
		if name == "CelebrateTeam":
			require(max_hand > 1.85 and max_pelvis > 1.0, "Teammates hop with both arms up")
		if name == "CarryProtect":
			require(min_left < 1.3 and max_hand < 1.35, "Carry protect keeps both hands at the ball")
		print(name, " ", clip.length, " s, hand height ", min_hand, "..", max_hand,
				" m, pelvis max ", max_pelvis, " m, root drift ", root_drift)
	print("M3_CONTACT_GODOT_PASS: 19 joints, ", DURATIONS.size(), " clips, root and sockets stable")


func run() -> void:
	check_player()
	if failures == 0:
		print("M3_GODOT_PASS")
	quit(int(failures != 0))
