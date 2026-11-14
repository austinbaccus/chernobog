extends SceneTree
## Headless test runner:
##   Godot --headless --path chernobog --script res://tests/run_tests.gd [-- filter]
## Exits with code 0 when every test passes, 1 otherwise.

const TEST_DIR := "res://tests/"


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	var filter := ""
	var args := OS.get_cmdline_user_args()
	if args.size() > 0:
		filter = args[0]
	var passed := 0
	var failed := 0
	# Script errors don't stop GDScript, so first make sure everything compiles.
	for path in _all_scripts("res://"):
		var s: GDScript = load(path)
		if s == null or not s.can_instantiate():
			failed += 1
			print("  FAIL compile %s" % path)
	var files := DirAccess.get_files_at(TEST_DIR)
	for f in files:
		if not f.begins_with("test_") or not f.ends_with(".gd") or f == "test_case.gd":
			continue
		var script: GDScript = load(TEST_DIR + f)
		for m in script.get_script_method_list():
			var name: String = m.name
			if not name.begins_with("test_"):
				continue
			if filter != "" and not (f + ":" + name).contains(filter):
				continue
			var inst: TestCase = script.new()
			inst.tree = self
			var t0 := Time.get_ticks_msec()
			await inst.call(name)
			var ms := Time.get_ticks_msec() - t0
			if inst.failures.is_empty():
				passed += 1
				print("  PASS %s:%s (%d ms)" % [f, name, ms])
			else:
				failed += 1
				print("  FAIL %s:%s" % [f, name])
				for msg in inst.failures:
					print("       - " + msg)
	print("\n%d passed, %d failed" % [passed, failed])
	quit(1 if failed > 0 else 0)


func _all_scripts(dir: String) -> Array[String]:
	var out: Array[String] = []
	for f in DirAccess.get_files_at(dir):
		if f.ends_with(".gd"):
			out.append(dir.path_join(f))
	for d in DirAccess.get_directories_at(dir):
		if not d.begins_with("."):
			out.append_array(_all_scripts(dir.path_join(d)))
	return out
