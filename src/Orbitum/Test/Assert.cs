using System;
using System.Collections.Generic;

namespace Orbitum.Test;

public static class Assert
{
    public static void IsTrue(bool condition)
    {
        if (!condition)
            throw new Exception("Expected true, got false.");
    }

    public static void IsFalse(bool condition)
    {
        IsTrue(!condition);
    }

    public static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"Expected {expected}, got {actual}.");
    }

    public static void ApproximatelyEqual(
        double expected, double actual, double tolerance = 1e-9)
    {
        if (!(Math.Abs(expected - actual) <= tolerance))
            throw new Exception($"Expected approximately {expected}, got {actual}.");
    }

    public static void ApproximatelyEqual(
        Vector3d expected,
        Vector3d actual,
        double tolerance = 1e-9)
    {
        Assert.ApproximatelyEqual(expected.x, actual.x, tolerance);
        Assert.ApproximatelyEqual(expected.y, actual.y, tolerance);
        Assert.ApproximatelyEqual(expected.z, actual.z, tolerance);
    }
}
