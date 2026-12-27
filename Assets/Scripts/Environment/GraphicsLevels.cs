using System.Text.RegularExpressions;

/// <summary>Automatic graphics levels, best first. Players never choose one.</summary>
public enum GraphicsLevel { Ultra = 0, High = 1, Medium = 2, Low = 3, Lowest = 4 }

/// <summary>
/// First guess of what a phone can draw, from its GPU name and memory. It only has to be roughly right:
/// <see cref="GraphicsLevelGovernor"/> corrects it from the measured frame rate.
/// </summary>
public static class DeviceGraphicsProfile
{
    /// <summary>Level for the GPU alone, or null when the name is not recognised.</summary>
    public static GraphicsLevel? FromGpu(string gpuName)
    {
        if (string.IsNullOrEmpty(gpuName)) return null;
        string gpu = gpuName.ToLowerInvariant();

        if (gpu.Contains("adreno"))
        {
            int n = NumberAfter(gpu, @"adreno\D*");
            if (n <= 0) return null;
            if (n < 530 || n == 702) return GraphicsLevel.Lowest;
            if (n < 615) return GraphicsLevel.Low;                // 530-540, 610-613
            if (n < 640 || n == 710) return GraphicsLevel.Medium; // 615-630
            if (n < 740 || n == 810) return GraphicsLevel.High;   // 640-690, 720-735
            return GraphicsLevel.Ultra;
        }
        if (gpu.Contains("immortalis")) return GraphicsLevel.Ultra;
        if (gpu.Contains("mali"))
        {
            int n = NumberAfter(gpu, @"mali-g");
            if (n < 0) return GraphicsLevel.Lowest;               // Mali-T and Mali-4xx
            if (n == 1) return GraphicsLevel.Ultra;               // Mali-G1
            if (n < 52) return GraphicsLevel.Lowest;              // G31, G51
            if (n == 52 || n == 310) return GraphicsLevel.Low;
            if (n < 77) return GraphicsLevel.Medium;              // G57, G68, G71, G72, G76
            if (n < 700) return GraphicsLevel.High;               // G77, G78, G610, G615
            return GraphicsLevel.Ultra;
        }
        if (gpu.Contains("xclipse"))
        {
            int n = NumberAfter(gpu, @"xclipse\D*");
            return n < 900 ? GraphicsLevel.Medium : n < 940 ? GraphicsLevel.High : GraphicsLevel.Ultra;
        }
        if (gpu.Contains("powervr"))
        {
            if (gpu.Contains("dxt")) return GraphicsLevel.High;
            return gpu.Contains("gm9") || gpu.Contains("bxm") ? GraphicsLevel.Low : GraphicsLevel.Lowest;
        }
        if (gpu.Contains("apple"))
        {
            if (Regex.IsMatch(gpu, @"apple m\d")) return GraphicsLevel.Ultra;
            int n = NumberAfter(gpu, @"apple a");
            if (n <= 0) return null;
            return n >= 15 ? GraphicsLevel.Ultra : n >= 12 ? GraphicsLevel.High : n == 11 ? GraphicsLevel.Medium : GraphicsLevel.Low;
        }
        return null;
    }

    /// <summary>
    /// Where the phone starts, and the best level it may ever climb to. The ceiling protects memory: larger
    /// render targets and longer view distances can get a 2-3 GB Android phone killed however fast its GPU is.
    /// iPhones get by with less RAM, so only the GPU counts there.
    /// </summary>
    public static void Choose(string gpuName, int ramMb, int cores, bool android, out GraphicsLevel start, out GraphicsLevel ceiling)
    {
        start = FromGpu(gpuName) ?? (ramMb <= 3200 ? GraphicsLevel.Low : GraphicsLevel.Medium);
        ceiling = GraphicsLevel.Ultra;
        if (!android) return;

        if (ramMb <= 2200) { start = Worse(start, GraphicsLevel.Lowest); ceiling = GraphicsLevel.Low; }
        else if (ramMb <= 3200) { start = Worse(start, GraphicsLevel.Low); ceiling = GraphicsLevel.Medium; }
        else if (ramMb <= 4600) { start = Worse(start, GraphicsLevel.Medium); ceiling = GraphicsLevel.High; }
        if (cores <= 4) start = Worse(start, GraphicsLevel.Low);
    }

    private static GraphicsLevel Worse(GraphicsLevel a, GraphicsLevel b) => a > b ? a : b;

    private static int NumberAfter(string text, string prefix)
    {
        Match m = Regex.Match(text, prefix + @"(\d+)");
        return m.Success && int.TryParse(m.Groups[1].Value, out int n) ? n : -1;
    }
}

/// <summary>
/// Decides when to change level. Pure logic, with time and measurements passed in, so it can be tested
/// without a phone.
///
/// It walks a ladder of (level, frame rate) steps. Down is quick: two slow 2 s windows, or one very slow one.
/// Up is careful: at once when frame timing proves clear headroom, otherwise as a trial after a steady minute.
/// Trials matter because many OpenGL ES phones report no GPU time and could otherwise never climb back.
/// A failed trial returns to the old step, doubles the wait, and after three failures is not tried again this session.
/// </summary>
public sealed class GraphicsLevelGovernor
{
    public readonly struct Step
    {
        public readonly GraphicsLevel Level;
        public readonly int Fps;
        public Step(GraphicsLevel level, int fps) { Level = level; Fps = fps; }
    }

    public static readonly Step[] Ladder =
    {
        new Step(GraphicsLevel.Ultra, 60),
        new Step(GraphicsLevel.High, 60),
        new Step(GraphicsLevel.Medium, 60),
        new Step(GraphicsLevel.Low, 60),
        new Step(GraphicsLevel.Low, 30),    // an even 30 feels better than jumping between 35 and 50
        new Step(GraphicsLevel.Lowest, 30),
    };

    // Android PowerManager thermal status values.
    public const int ThermalModerate = 2, ThermalSevere = 3;

    private const float FirstTrialWait = 60f;
    private const float TrialSeconds = 20f;
    private const float ThermalStepSeconds = 30f;
    private const int HeadroomWindows = 5;
    private const int MaxFailedTrials = 3;

    private readonly int best;
    private readonly int[] failedTrials = new int[Ladder.Length];
    private int slowWindows, fastWindows;
    private float steadyTime, trialTime, sinceThermalStep = ThermalStepSeconds;

    public int Index { get; private set; }
    /// <summary>The last step known to hold. This is what gets saved, never an unproven trial.</summary>
    public int StableIndex { get; private set; }
    public bool InTrial { get; private set; }
    public Step Current => Ladder[Index];

    public GraphicsLevelGovernor(int startIndex, GraphicsLevel ceiling)
    {
        best = FirstIndexOf(ceiling);
        Index = StableIndex = Clamp(startIndex);
    }

    /// <summary>Weak levels start at 30 FPS; a trial lifts them to 60 if the phone can hold it.</summary>
    public static int StartIndexOf(GraphicsLevel level) => level == GraphicsLevel.Low ? 4 : FirstIndexOf(level);

    private static int FirstIndexOf(GraphicsLevel level)
    {
        for (int i = 0; i < Ladder.Length; i++) if (Ladder[i].Level == level) return i;
        return Ladder.Length - 1;
    }

    /// <summary>
    /// Feed one measured window. <paramref name="worstMs"/> is the slower of CPU and GPU frame time, or 0 when
    /// the phone does not report it. Returns true when <see cref="Current"/> changed.
    /// </summary>
    public bool Evaluate(float fps, float seconds, double worstMs, int thermalStatus)
    {
        sinceThermalStep += seconds;

        if (thermalStatus >= ThermalSevere && sinceThermalStep >= ThermalStepSeconds && Index < Ladder.Length - 1)
        {
            // Heat passes, so this is neither a failed trial nor something to remember for next launch.
            sinceThermalStep = 0f;
            Move(Index + 1);
            InTrial = false;
            return true;
        }

        float target = Current.Fps;
        bool slow = fps < target * (target <= 30 ? 0.9f : 0.85f);
        slowWindows = slow ? slowWindows + 1 : 0;

        if (slow)
        {
            steadyTime = 0f;
            fastWindows = 0;
            bool clearlyTooHeavy = InTrial || fps < target * 0.5f;
            if (Index == Ladder.Length - 1 || (slowWindows < 2 && !clearlyTooHeavy)) return false;

            if (InTrial) failedTrials[Index]++;
            Move(Index + 1);
            StableIndex = Index;
            InTrial = false;
            return true;
        }

        steadyTime += seconds;
        if (InTrial)
        {
            trialTime += seconds;
            if (trialTime < TrialSeconds) return false;
            InTrial = false;
            StableIndex = Index;
            failedTrials[Index] = 0;
            steadyTime = 0f;
        }

        int next = Index - 1;
        if (next < best || thermalStatus >= ThermalModerate || failedTrials[next] >= MaxFailedTrials) return false;

        // Under a 30 FPS cap phones lower their clocks, so frame times look slow and prove nothing.
        bool headroom = target > 30 && worstMs > 0 && worstMs < 1000.0 / Ladder[next].Fps * 0.6;
        fastWindows = headroom ? fastWindows + 1 : 0;

        bool proven = fastWindows >= HeadroomWindows && failedTrials[next] == 0;
        if (!proven && steadyTime < FirstTrialWait * (1 << failedTrials[next])) return false;

        Move(next);
        InTrial = true;
        trialTime = 0f;
        return true;
    }

    public void Force(int index)
    {
        Move(index);
        InTrial = false;
    }

    private void Move(int index)
    {
        Index = Clamp(index);
        slowWindows = fastWindows = 0;
        steadyTime = 0f;
    }

    private int Clamp(int index) => index < best ? best : index >= Ladder.Length ? Ladder.Length - 1 : index;
}
