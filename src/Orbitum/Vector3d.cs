namespace Orbitum;

public struct Vector3d(double x, double y, double z)
{
    public double x = x;
    public double y = y;
    public double z = z;

    public static Vector3d Zero => default;
}
