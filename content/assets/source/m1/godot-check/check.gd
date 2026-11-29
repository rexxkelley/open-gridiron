extends SceneTree

const DURATIONS := {
	"Idle": 2.0, "Walk": 28.0 / 30.0, "Jog": 22.0 / 30.0, "Run": 21.0 / 30.0,
	"Sprint": 19.0 / 30.0, "StrafeLeft": 24.0 / 30.0, "StrafeRight": 24.0 / 30.0,
	"Backpedal": 24.0 / 30.0, "Brake": 21.0 / 30.0, "CutLeft": 18.0 / 30.0,
	"CutRight": 18.0 / 30.0,
}

var failures: int


func _initialize() -> void:
	call_deferred("run")


func require(condition: bool, description: String) -> void:
	if not condition:
		failures += 1
		push_error(description)


func check_clip(skeleton: Skeleton3D, player: AnimationPlayer, name: String) -> void:
	require(player.has_animation(name), "Imported clip " + name)
	if not player.has_animation(name):
		return
	var clip := player.get_animation(name)
	require(is_equal_approx(clip.length, DURATIONS[name]), "Duration " + name)
	var root_index := skeleton.find_bone("Root")
	var left_foot := skeleton.find_bone("Foot.L")
	var left_thigh := skeleton.find_bone("Thigh.L")
	player.play(name)
	player.advance(0.0)
	var first := skeleton.get_bone_pose_rotation(left_thigh)
	var min_forward := INF
	var max_forward := -INF
	var min_lateral := INF
	var max_lateral := -INF
	var max_root_drift := 0.0
	for sample in range(roundi(clip.length * 120.0) + 1):
		player.seek(sample / 120.0, true)
		var transform := skeleton.get_bone_global_pose(root_index)
		max_root_drift = maxf(max_root_drift, transform.origin.length())
		require(transform.basis.is_equal_approx(skeleton.get_bone_rest(root_index).basis),
				"Stationary root orientation " + name)
		var ankle := skeleton.get_bone_global_pose(left_foot).origin
		min_forward = minf(min_forward, ankle.z)
		max_forward = maxf(max_forward, ankle.z)
		min_lateral = minf(min_lateral, ankle.x)
		max_lateral = maxf(max_lateral, ankle.x)
	require(max_root_drift < 0.00001, "Stationary root translation " + name)
	var ending := skeleton.get_bone_pose_rotation(left_thigh)
	if name.begins_with("Cut") or name == "Brake":
		require(absf(first.dot(ending)) < 0.9999, "Distinct transition endpoints " + name)
	else:
		require(absf(first.dot(ending)) > 0.9999, "Cycle endpoint continuity " + name)
	if name.begins_with("Strafe"):
		require(max_lateral - min_lateral > 0.25, "Lateral stride " + name)
	elif name != "Idle":
		require(max_forward - min_forward > 0.2, "Forward or rearward stride " + name)
	print(name, " ", clip.length, " s, root drift ", max_root_drift)


func check_playback_steps(skeleton: Skeleton3D, player: AnimationPlayer) -> void:
	var ankle := skeleton.find_bone("Foot.L")
	for clip in ["Jog", "Sprint", "Brake"]:
		player.play(clip)
		player.advance(0.0)
		player.seek(0.3, true)
		var reference := skeleton.get_bone_global_pose(ankle)
		for rate in [30, 60, 120]:
			player.seek(0.0, true)
			for frame in range(roundi(rate * 0.3)):
				player.advance(1.0 / rate)
			require(skeleton.get_bone_global_pose(ankle).is_equal_approx(reference),
					"Equal pose at 0.3 s for %s at %d Hz" % [clip, rate])
	print("Jog, Sprint and Brake agree at 0.3 s at 30/60/120 Hz")


func run() -> void:
	var packed := load("res://player.glb") as PackedScene
	if packed == null:
		push_error("Player GLB did not import")
		quit(1)
		return
	var model := packed.instantiate() as Node3D
	root.add_child(model)
	var skeletons := model.find_children("*", "Skeleton3D")
	var players := model.find_children("*", "AnimationPlayer")
	var meshes := model.find_children("*", "MeshInstance3D")
	if skeletons.size() != 1 or players.size() != 1 or meshes.size() != 1:
		push_error("Expected one skeleton, animation player and mesh")
		quit(1)
		return
	var skeleton := skeletons[0] as Skeleton3D
	var player := players[0] as AnimationPlayer
	var mesh := meshes[0] as MeshInstance3D
	require(mesh.skin != null and mesh.skin.get_bind_count() == 19, "One 19-joint skin")
	var names: Array[String] = ["Root", "Pelvis", "Chest", "Head", "HelmetSocket"]
	for side in [".L", ".R"]:
		for joint in ["UpperArm", "Forearm", "Thigh", "Shin", "Foot", "HandSocket", "ShoulderSocket"]:
			names.append(joint + side)
	for joint in names:
		require(skeleton.find_bone(joint) >= 0, "Joint " + joint)
	if failures > 0:
		quit(1)
		return
	var bounds := mesh.global_transform * mesh.get_aabb()
	require(absf(bounds.position.y) < 0.00001 and absf(bounds.end.y - 1.912) < 0.015,
			"Grounded meter-scale rest bounds")
	print("Godot rest bounds ", bounds)
	require(skeleton.get_bone_global_rest(skeleton.find_bone("Foot.L")).origin.x > 0,
			"Left is positive X")
	var materials: Array[String] = []
	for index in mesh.mesh.get_surface_count():
		var material := mesh.get_active_material(index) as StandardMaterial3D
		materials.append(material.resource_name)
		if material.resource_name in ["Jersey", "JerseyTrim", "Pants"]:
			require(material.normal_enabled and material.normal_texture != null,
					"Embedded fabric normal map on " + material.resource_name)
	require(materials.size() == 8 and "Helmet" in materials and "Jersey" in materials,
			"Eight material surfaces include Jersey and Helmet")
	require(bounds.end.z > -bounds.position.z, "Facemask and toe extend toward positive Z")
	for name: String in DURATIONS:
		check_clip(skeleton, player, name)
	if failures == 0:
		check_playback_steps(skeleton, player)
	if failures == 0:
		print("M1_PLAYER_GODOT_PASS")
	quit(int(failures != 0))
