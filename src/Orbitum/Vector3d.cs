namespace Orbitum;

public struct Vector3d(double x, double y, double z)
{
    public double x = x;
    public double y = y;
    public double z = z;

    public readonly override string ToString() {
        return $"({x}, {y}, {z})";
    }

    public static Vector3d Zero => default;

    public static Vector3d operator +(Vector3d a, Vector3d b)
        => new(a.x + b.x, a.y + b.y, a.z + b.z);

    public static Vector3d operator -(Vector3d a, Vector3d b)
        => new(a.x - b.x, a.y - b.y, a.z - b.z);

    public static Vector3d operator *(Vector3d v, double s)
        => new(v.x * s, v.y * s, v.z * s);

    public static Vector3d operator *(double s, Vector3d v)
        => v * s;

    public static Vector3d operator /(Vector3d v, double s)
        => new(v.x / s, v.y / s, v.z / s);
}
