using Godot;
using System;

using Orbitum.Core;
using Orbitum;

public class SpaceEngineLogger : ILogger {
    public void Info(string message)
        => GD.Print("Orbitum: " + message);

    public void Warning(string message)
        => GD.PushWarning("Orbitum: " + message);

    public void Error(string message)
        => GD.PushError("Orbitum: " + message);
}

public partial class SpaceEngine : Node
{
    // Called when the node enters the scene tree for the first time.
    public override void _Ready()
    {
        Core core = new(new SpaceEngineLogger());
        core.Init();

        GD.Print("Hello from c# to Godot!!!");
        GD.Print($"Status: {core.GlobalStatus}");

    }

    // Called every frame. 'delta' is the elapsed time since the previous frame.
    public override void _Process(double delta)
    {
    }
}
