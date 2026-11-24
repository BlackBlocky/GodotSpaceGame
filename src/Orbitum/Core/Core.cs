namespace Orbitum.Core;

public class Core(ILogger logger)
{
    private readonly ILogger logger = logger;
    public string GlobalStatus {
        get; private set;
    }

    public void Init()
    {
        GlobalStatus = "Init";
        logger.Info("Hello from the engine!");
    }

}
