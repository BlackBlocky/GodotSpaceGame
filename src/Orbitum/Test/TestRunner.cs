namespace Orbitum.Test;

using System;
using System.Reflection;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Threading;

[AttributeUsage(AttributeTargets.Method)]
public sealed class OrbitumTestAttribute(
    string name,
    int repeat = 0,
    int timeoutMs = 5000,
    bool isBenchmark = false
) : Attribute
{
    public string Name { get; } = name;
    public int Repeat { get; } = repeat;
    public int TimeoutMs { get; } = timeoutMs;
    public bool IsBenchmark { get; } = isBenchmark;
}

internal sealed class TestNoOpLogger : ILogger
{
    public void Info(string message) { }
    public void Warning(string message) { }
    public void Error(string message) { }
}


public class TestRunner() {

    private const string RED = "\u001b[1;31m";
    private const string GREEN = "\u001b[1;32m";
    private const string BOLD = "\u001b[1m";

    private const string RESET_COLOR = "\u001b[39m";
    private const string RESET_BOLD = "\u001b[22m";
    private const string RESET_COLOR_BOLD = "\u001b[22;39m";

    private static readonly AsyncLocal<ILogger?> currentLogger = new();

    public static ILogger Logger => currentLogger.Value
        ?? throw new InvalidOperationException("The test logger is only available while a test is running.");

    public static void RunTests(ILogger logger, bool runUnit, bool runBenchmark)
    {
        Assembly assembly = typeof(OrbitumTestAttribute).Assembly;

        logger.Info($"{BOLD}Running Tests...{RESET_BOLD}");

        int successfullTests = 0;
        int totalTests = 0;

        foreach (Type type in assembly.GetTypes())
        {
            foreach (MethodInfo method in type.GetMethods(
                BindingFlags.Static |
                BindingFlags.Public |
                BindingFlags.NonPublic))
            {
                var attribute = method.GetCustomAttribute<OrbitumTestAttribute>();
                if (attribute == null) continue;

                if ((attribute.IsBenchmark && !runBenchmark) || (!attribute.IsBenchmark && !runUnit)) continue;

                if (RunTest(method, logger, attribute!)) successfullTests++;
                totalTests++;
            }
        }

        string outputStart = (successfullTests == totalTests) ? $"{GREEN}SUCCESS" : $"{RED}FAIL";
        logger.Info($"{outputStart} - {successfullTests}/{totalTests} been succesfull!{RESET_COLOR_BOLD}");
    }

    // returns true on success
    private static bool RunTest(MethodInfo method, ILogger logger, OrbitumTestAttribute attribute)
    {
        Stopwatch sw = new();
        bool testSuccessfull = true;

        string exceptionLog = "";

        try
        {
            Action test = method.CreateDelegate<Action>();

            Task task = Task.Run(() =>
            {
                ILogger? previousLogger = currentLogger.Value;
                currentLogger.Value = logger;
                sw.Start();

                try
                {
                    for (int i = 0; i <= attribute.Repeat; i++)
                    {
                        test();
                    }
                }
                finally
                {
                    sw.Stop();
                    currentLogger.Value = previousLogger;
                }
            });

            task.WaitAsync(TimeSpan.FromMilliseconds(attribute.TimeoutMs))
                .GetAwaiter()
                .GetResult();
        }
        catch (Exception e)
        {
            exceptionLog = RED + e.GetBaseException().ToString() + RESET_COLOR_BOLD;
            testSuccessfull = false;
        }

        // Log results
        string resultTag = (testSuccessfull) ? $"{GREEN}SUCCESS{RESET_COLOR_BOLD}" : $"{RED}FAILED{RESET_COLOR_BOLD}";
        double elapsedTime = sw.Elapsed.TotalMilliseconds;
        string totalTime = FormatTime(elapsedTime);
        string averageTime = FormatTime(elapsedTime / (attribute.Repeat + 1));
        logger.Info(
            $"{resultTag} - {attribute.Name} {BOLD}" +
            $"[took {totalTime}] " +
            $"[average {averageTime}] " +
            $"[repeated {attribute.Repeat}]{RESET_BOLD}"
        );

        if (exceptionLog.Length > 0) logger.Info("\n" + exceptionLog);

        return testSuccessfull;
    }

    private static string FormatTime(double ms)
    {
        if (ms >= 1000)
            return $"{ms / 1000:F2}s";

        if (ms >= 1)
            return $"{ms:F2}ms";

        if (ms >= 0.001)
            return $"{ms * 1000:F2}µs";

        return $"{ms * 1_000_000:F2}ns";
    }
}
