using System.Runtime.InteropServices;

namespace LLMClient.Core.Persistence;

/// <summary>A query can only score vectors from the same encoder revision.
/// All current encoders persist unit vectors as native float32 values.</summary>
public sealed class VectorQuery
{
    private readonly float[] _values;
    private readonly double _norm;
    public string Version { get; }

    public VectorQuery(string version, float[] values)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentNullException.ThrowIfNull(values);
        Version = version;
        _values = (float[])values.Clone();
        foreach (var value in _values) _norm += (double)value * value;
        if (!double.IsFinite(_norm) || _norm <= 0) throw new ArgumentException("Expected a finite nonzero vector.");
    }

    public float? Score(string? version, byte[]? data)
    {
        if (Version != version || data is null || data.Length != _values.Length * sizeof(float))
            return null;
        var stored = MemoryMarshal.Cast<byte, float>(data.AsSpan());
        double dot = 0, norm = 0;
        for (var i = 0; i < stored.Length; i++)
        {
            dot += (double)_values[i] * stored[i];
            norm += (double)stored[i] * stored[i];
        }
        if (!double.IsFinite(norm) || norm <= 0 || !double.IsFinite(dot)) return null;
        return Math.Clamp((float)(dot / Math.Sqrt(_norm * norm)), -1, 1);
    }
}
