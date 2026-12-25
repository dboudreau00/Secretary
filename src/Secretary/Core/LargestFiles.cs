namespace Secretary.Core;

sealed record LargeFile(string Path, long Size, FileKind Kind, DateTime Changed);

// Keeps the largest items seen so far. Threads offer only items above the threshold, so the lock stays quiet.
sealed class Largest<T>
{
  readonly int capacity;
  readonly SortedDictionary<(long Size, int Order), T> items = new();
  int offered;
  long threshold = -1;

  public Largest(int capacity) => this.capacity = capacity;

  public int Capacity => capacity;

  public long Threshold => Interlocked.Read(ref threshold);

  public void Offer(long size, T item)
  {
    lock (items)
    {
      items.Add((size, --offered), item);
      if (items.Count > capacity) items.Remove(items.Keys.First());
      if (items.Count == capacity) Interlocked.Exchange(ref threshold, items.Keys.First().Size);
    }
  }

  // Largest first.
  public IReadOnlyList<T> Snapshot()
  {
    lock (items) return items.Values.Reverse().ToList();
  }
}
