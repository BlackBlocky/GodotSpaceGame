using Godot;
using System;

public partial class SpaceEngine : Node
{
	// Called when the node enters the scene tree for the first time.
	public override void _Ready()
	{
        GD.Print("Hello from c# to Godot!!!");

	}

	// Called every frame. 'delta' is the elapsed time since the previous frame.
	public override void _Process(double delta)
	{
	}
}
