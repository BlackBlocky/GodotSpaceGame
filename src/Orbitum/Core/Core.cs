namespace Orbitum.Core;

using System.Threading;
using System;

using Orbitum.Simulation;

public class Core(ILogger logger)
{
    private readonly ILogger logger = logger;

    public const double TPS = 60.0;
    public const double DELTA_TIME = 1.0 / TPS;

    private readonly SemaphoreSlim tickSignal = new(0);
    private readonly CancellationTokenSource cancellation = new();

    private readonly object simulationLock = new();

    private readonly Simulation simulation = new(logger);
    public readonly CommandManager command = new(logger);

    private void Init()
    {
        logger.Info("Starting Orbitum");
    }

    public void RequestSimulationTick()
    {
        tickSignal.Release();
    }

    // Blocking: Doesnt run in simulation-thread!
    public void ProcessCommandsOnly()
    {
        lock (simulationLock)
        {
            command.ProcessCommands(simulation);
        }
    }

    public void CoreSimulationLoop()
    {
        Init();

        try
        {
            while (true)
            {
                tickSignal.Wait(cancellation.Token);

                lock (simulationLock)
                {
                    command.ProcessCommands(simulation);
                    simulation.DoTick(DELTA_TIME);
                }
            }
        }
        catch (OperationCanceledException)
            when (cancellation.IsCancellationRequested)
        {
            logger.Info("Stopping Orbitum");
        }
    }

    public void Stop()
    {
        cancellation.Cancel();
    }
}
