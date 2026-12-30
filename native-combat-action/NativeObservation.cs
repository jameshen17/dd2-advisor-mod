using System;

// Observation must never suppress normal processing.
internal static partial class NativeObservation
{
    internal static void Guard(Action observe, Action invalidate, Action<Exception> warn)
    {
        try { observe(); }
        catch (Exception error)
        {
            try { if (invalidate != null) invalidate(); } catch (Exception) { }
            try { warn(error); } catch (Exception) { }
        }
    }

    internal static float Stress(Func<float> read, Action<Exception> warn)
    {
        try { return read(); }
        catch (Exception error)
        {
            try { warn(error); } catch (Exception) { }
            return float.NaN;
        }
    }
}
