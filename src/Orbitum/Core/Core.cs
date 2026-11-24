namespace Orbitum.Core;

public class Core
{
    private readonly ILogger logger;
    public string GlobalStatus {
        get; private set;
    }

    public Core(ILogger logger) {
        this.logger = logger;
    }

    public void Init()
    {
        GlobalStatus = "Init";
        logger.Info("Hello from the engine!");
    }

}
