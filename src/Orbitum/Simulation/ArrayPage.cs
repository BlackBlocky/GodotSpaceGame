namespace Orbitum.Simulation;

class ArrayPage<T>(int pageSize) where T : unmanaged {
    public readonly T[] Array = new T[pageSize];
    public int PageSize => Array.Length;
    public int slotsTaken = 0; // Trusted to be used correcly
}
