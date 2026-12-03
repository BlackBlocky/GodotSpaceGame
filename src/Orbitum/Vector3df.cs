namespace Orbitum;

public struct Vector3df(float x, float y, float z)
{
    public float x = x;
    public float y = y;
    public float z = z;

    public readonly override string ToString() {
        return $"({x}, {y}, {z})";
    }

    public static Vector3d Zero => default;
}
