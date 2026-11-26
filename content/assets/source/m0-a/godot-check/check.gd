extends SceneTree

var failures: Array[String] = []


func _initialize() -> void:
	call_deferred("run")


func require(condition: bool, description: String) -> void:
	if not condition:
		failures.append(description)
		push_error(description)


func mount(path: String) -> Node3D:
	var scene := load(path) as PackedScene
	require(scene != null, "Imported PackedScene exists: " + path)
	if scene == null:
		return null
	var instance := scene.instantiate() as Node3D
	root.add_child(instance)
	return instance


func check_marker(scene: Node3D, marker: String, expected: Vector3) -> void:
	var node := scene.find_child(marker) as Node3D
	require(node != null and node.global_position.is_equal_approx(expected), marker)
	if node != null:
		print(marker, " = ", node.global_position)


func check_calibration(scene: Node3D) -> void:
	check_marker(scene, "GroundOrigin", Vector3.ZERO)
	check_marker(scene, "ForwardTip", Vector3(0, 0, 1))
	check_marker(scene, "LeftTip", Vector3(1, 0, 0))
	var cube := scene.find_child("MeterCube") as MeshInstance3D
	require(cube != null, "MeterCube mesh exists")
	if cube != null:
		var bounds := cube.global_transform * cube.get_aabb()
		require(bounds.size.is_equal_approx(Vector3.ONE), "Cube size is 1 x 1 x 1 m")
		require(bounds.position.is_equal_approx(Vector3(-1.15, 0, -1.15)), "Cube rests on ground")
		print("MeterCube bounds = ", bounds)
	for entry in [["MeterCube", "MeterIvory"], ["ForwardArrow", "ForwardCyan"],
			["LeftArrow", "LeftCoral"], ["GroundDisc", "GroundAmber"]]:
		var mesh := scene.find_child(entry[0]) as MeshInstance3D
		var surface := mesh.get_active_material(0) as StandardMaterial3D if mesh != null else null
		require(surface != null and surface.resource_name == entry[1], "Imported material " + entry[1])


func check_player(scene: Node3D) -> void:
	check_marker(scene, "PlayerGroundOrigin", Vector3.ZERO)
	var skeletons := scene.find_children("*", "Skeleton3D")
	var players := scene.find_children("*", "AnimationPlayer")
	require(skeletons.size() == 1 and players.size() == 1, "One skeleton and one animation player")
	if skeletons.size() != 1 or players.size() != 1:
		return
	var skeleton := skeletons[0] as Skeleton3D
	var player := players[0] as AnimationPlayer
	var root_bone := skeleton.find_bone("Root")
	var chest := skeleton.find_bone("Chest")
	require(skeleton.get_bone_count() == 19 and root_bone >= 0 and chest >= 0, "19 joints including Root and Chest")
	var bone_names := skeleton.get_concatenated_bone_names()
	print("Skeleton bones = ", bone_names)
	var minimum := INF
	var maximum := -INF
	for node in scene.find_children("*", "MeshInstance3D"):
		var mesh := node as MeshInstance3D
		require(mesh.skin != null, "Skin exists for " + str(mesh.name))
		var bounds := mesh.global_transform * mesh.get_aabb()
		minimum = minf(minimum, bounds.position.y)
		maximum = maxf(maximum, bounds.end.y)
		require(mesh.get_active_material(0) is StandardMaterial3D, "Material exists for " + str(mesh.name))
	require(is_zero_approx(minimum) and is_equal_approx(maximum, 1.9), "Player rests at Y=0 and is 1.9 m tall")
	print("Player Y bounds = ", minimum, " to ", maximum)
	require(player.has_animation("Idle"), "Idle clip exists")
	if root_bone < 0 or chest < 0 or not player.has_animation("Idle"):
		return
	var duration := player.get_animation("Idle").length
	require(is_equal_approx(duration, 2.0), "Idle is two seconds")
	player.play("Idle")
	player.advance(0)
	var start := skeleton.get_bone_pose_rotation(chest)
	player.advance(1.0)
	var middle := skeleton.get_bone_pose_rotation(chest)
	player.advance(1.0)
	var finish := skeleton.get_bone_pose_rotation(chest)
	var movement := start.angle_to(middle)
	require(absf(rad_to_deg(movement) - 3.0) < 0.05, "Idle moves Chest by three degrees")
	require(start.is_equal_approx(finish), "Idle endpoints match")
	require(skeleton.get_bone_pose_position(root_bone).is_zero_approx(), "Root remains at ground origin")
	print("Idle = ", duration, " s, chest excursion = ", rad_to_deg(movement), " degrees")


func run() -> void:
	var calibration := mount("res://calibration.glb")
	var player := mount("res://player.glb")
	if calibration != null:
		check_calibration(calibration)
	if player != null:
		check_player(player)
	if failures.is_empty():
		print("M0_A_GODOT_PASS")
	quit(int(not failures.is_empty()))
