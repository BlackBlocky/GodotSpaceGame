extends OrbitumNode


# Called when the node enters the scene tree for the first time.
func _ready() -> void:
	super._ready()

func _physics_process(delta: float) -> void:
	super._physics_process(delta)

func _orbitum_update(delta: float) -> void:
	super._orbitum_update(delta)
	
	if orbitum_id == -1:
		return
	
	if Input.is_action_pressed("left"):
		SpaceEngine.Command_AccelerateGlobal(orbitum_id, Vector3.RIGHT)
	if Input.is_action_pressed("right"):
		SpaceEngine.Command_AccelerateGlobal(orbitum_id, Vector3.LEFT)
	if Input.is_action_pressed("up"):
		SpaceEngine.Command_AccelerateGlobal(orbitum_id, Vector3.BACK)
	if Input.is_action_pressed("down"):
		SpaceEngine.Command_AccelerateGlobal(orbitum_id, Vector3.FORWARD)
	
