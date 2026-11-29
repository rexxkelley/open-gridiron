extends SceneTree

const DURATIONS := {
	"PreSnap": 2.0, "ReceiveSnap": 0.8, "Dropback": 1.2, "Carry": 0.8,
	"Throw": 1.0, "CatchRun": 1.2, "CatchHigh": 0.9, "CatchLow": 0.9,
	"ThrowBullet": 0.8, "ThrowLob": 1.1,
	"ThrowRunLeft": 0.7, "ThrowRunRight": 0.7,
}
const LOOPS := ["PreSnap", "Carry"]

var failures: int


func _initialize() -> void:
	call_deferred("run")


func require(condition: bool, description: String) -> void:
	if not condition:
		failures += 1
		push_error(description)


func check_football() -> void:
	var packed := load("res://football.glb") as PackedScene
	if packed == null:
		push_error("football.glb did not import")
		failures += 1
		return
	var model := packed.instantiate() as Node3D
	root.add_child(model)
	var meshes := model.find_children("*", "MeshInstance3D")
	require(meshes.size() == 1, "One football mesh")
	if meshes.size() != 1:
		return
	var mesh := meshes[0] as MeshInstance3D
	var bounds := mesh.global_transform * mesh.get_aabb()
	print("Football bounds ", bounds)
	require(absf(bounds.size.z - 0.280) < 0.002, "Long axis is GLB/Godot +Z")
	require(bounds.size.z > bounds.size.x * 1.4, "Long axis dominates the short axis")
	require(bounds.size.x < 0.19 and bounds.size.y < 0.19, "Short axis under 19 cm")
	require(absf(bounds.get_center().x) < 0.002, "Origin centred on X")
	require(absf(bounds.get_center().z) < 0.002, "Origin centred on Z")
	require(absf(bounds.get_center().y) < 0.005, "Origin near the geometric centre on Y")
	var materials: Array[String] = []
	for index in mesh.mesh.get_surface_count():
		materials.append(mesh.get_active_material(index).resource_name)
	require(materials.size() == 5, "Five football material surfaces")
	require("FootballLeather" in materials and "FootballLace" in materials
			and "FootballStripe" in materials and "FootballPanelSeam" in materials,
			"Leather, laces, stripes and panel seams imported")
	print("M2_FOOTBALL_GODOT_PASS: ", materials)


func check_player() -> void:
	var packed := load("res://player-actions.glb") as PackedScene
	if packed == null:
		push_error("player-actions.glb did not import")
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
	var root_index := skeleton.find_bone("Root")
	var hand_index := skeleton.find_bone("HandSocket.R")
	for name: String in DURATIONS:
		require(player.has_animation(name), "Imported clip " + name)
		if not player.has_animation(name):
			continue
		var clip := player.get_animation(name)
		require(is_equal_approx(clip.length, DURATIONS[name]), "Duration " + name)
		player.play(name)
		player.advance(0.0)
		var hand_first := skeleton.get_bone_global_pose(hand_index).origin
		var socket_first := skeleton.get_bone_pose(hand_index)
		var travel := 0.0
		var min_height := INF
		var max_height := -INF
		var root_drift := 0.0
		var socket_drift := 0.0
		for sample in range(roundi(clip.length * 120.0) + 1):
			player.seek(sample / 120.0, true)
			var root := skeleton.get_bone_global_pose(root_index)
			root_drift = maxf(root_drift, root.origin.length())
			require(root.basis.is_equal_approx(skeleton.get_bone_rest(root_index).basis),
					"Stationary root orientation " + name)
			var hand := skeleton.get_bone_global_pose(hand_index).origin
			travel = maxf(travel, hand.distance_to(hand_first))
			min_height = minf(min_height, hand.y)
			max_height = maxf(max_height, hand.y)
			socket_drift = maxf(socket_drift,
					(skeleton.get_bone_pose(hand_index).origin - socket_first.origin).length())
			require(skeleton.get_bone_pose(hand_index).basis.is_equal_approx(socket_first.basis),
					"Stable right hand socket " + name)
		require(root_drift < 0.00001, "Stationary root translation " + name)
		require(socket_drift < 0.00001, "Stable right hand socket translation " + name)
		if name in LOOPS:
			player.seek(0.0, true)
			var first := skeleton.get_bone_global_pose(hand_index)
			player.seek(clip.length, true)
			require(first.is_equal_approx(skeleton.get_bone_global_pose(hand_index)),
					"Cycle endpoint continuity " + name)
		if name == "ReceiveSnap":
			require(travel > 0.1, "Snap reception hand travel")
		if name.begins_with("Throw"):
			require(travel > 0.2 and max_height > 1.5, "Throw hand extension")
		if name == "CatchRun":
			require(travel > 0.2, "Catch-and-run hand travel")
		if name == "CatchHigh":
			require(max_height > 1.7, "High catch reaches above the helmet")
		if name == "CatchLow":
			require(min_height < 0.8, "Low catch reaches the shin band")
		print(name, " ", clip.length, " s, hand travel ", travel, " m, root drift ", root_drift)
	print("M2_ACTIONS_GODOT_PASS: 19 joints, ", DURATIONS.size(), " clips, root and right hand stable")


func run() -> void:
	check_football()
	check_player()
	if failures == 0:
		print("M2_GODOT_PASS")
	quit(int(failures != 0))
