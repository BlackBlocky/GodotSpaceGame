class_name OrbitumNode
extends Node3D

# important: every subclass needs to call _ready(), _physics_process(), _orbitum_update()

@export var mass: float = 100.0

@export var initial_position: Vector3 = Vector3.ZERO
@export var initial_velocity: Vector3 = Vector3.ZERO
@export var initial_rotation: Quaternion = Quaternion.IDENTITY

@onready var next_position: Vector3 = Vector3(initial_position)
#@onready var next_velocity: Vector3 = Vector3(initial_velocity)
@onready var next_rotation: Quaternion = Quaternion(initial_rotation)

var orbitum_id: int = -1 # !!value will be replaced by orbitum.

static var create_job_id_counter: int = 0
var createJobId: int = -1

# Setup internal structure and generate and connect Orbitum instance 
func _ready() -> void:
	createJobId = create_job_id_counter
	create_job_id_counter += 1
	
	physics_interpolation_mode = Node.PHYSICS_INTERPOLATION_MODE_ON
	
	self.position = initial_position
	self.quaternion = initial_rotation
	
	reset_physics_interpolation()
	
	SpaceEngine.RegisterAndSpawnObject(createJobId, self, initial_position, initial_velocity, initial_rotation, mass)

func _physics_process(delta: float) -> void:
	self.position = next_position
	self.quaternion = next_rotation

# Intended for parsing commands to orbitum
func _orbitum_update(delta: float) -> void:
	pass
