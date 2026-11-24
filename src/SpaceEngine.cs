using Godot;
using System;
using System.Threading;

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
    readonly Core core = new(new SpaceEngineLogger());

    // Called when the node enters the scene tree for the first time.
    public override void _Ready()
    {
        Thread simulationThread = new(core.CoreSimulationLoop);
        simulationThread.Start();
    }

    // Called every frame. 'delta' is the elapsed time since the previous frame.
    public override void _Process(double delta)
    {

    }

    public override void _Input(InputEvent @event)
    {
        if (@event is InputEventKey key
            && key.Pressed
            && !key.Echo
            && key.Keycode == Key.Space)
        {
            core.RequestSimulationTick();
        }
    }
}
