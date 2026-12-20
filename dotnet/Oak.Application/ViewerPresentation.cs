namespace Oak.Application;

public enum ViewerFpsSource { PresentationFeedback, DeliveredFrames }

public readonly record struct ViewerFpsReading(ViewerFpsSource Source, double FramesPerSecond);

public sealed partial class ViewerPresentation
{
    private const double WindowSeconds = 1;
    private const double MinimumSpanSeconds = .25;
    private const double RefreshSeconds = .25;
    private readonly Track presentation = new(), delivered = new();
    private double lastElapsed = double.NaN, nextRefresh = double.NaN;

    public ViewerFpsReading? Reading { get; private set; }

    public void Reset()
    {
        presentation.Reset();
        delivered.Reset();
        Reading = null;
        lastElapsed = nextRefresh = double.NaN;
    }

    public ViewerFpsReading? Sample(long presentationTag, long deliveredTag, double elapsedSeconds)
    {
        if (!double.IsFinite(elapsedSeconds) || elapsedSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(elapsedSeconds));
        if (elapsedSeconds < lastElapsed) Reset();
        lastElapsed = elapsedSeconds;
        presentation.Observe(presentationTag, elapsedSeconds);
        delivered.Observe(deliveredTag, elapsedSeconds);
        if (elapsedSeconds < nextRefresh) return Reading;
        nextRefresh = elapsedSeconds + RefreshSeconds;

        double? presentedRate = presentation.Measure(elapsedSeconds);
        double? deliveredRate = delivered.Measure(elapsedSeconds);
        Reading = presentedRate is double presented ? new(ViewerFpsSource.PresentationFeedback, presented) :
            deliveredRate is double deliveredFps ? new(ViewerFpsSource.DeliveredFrames, deliveredFps) : null;
        return Reading;
    }

    private sealed class Track
    {
        private readonly Queue<double> arrivals = new();
        private long previousTag;
        private bool initialized;
        private double last;

        public void Reset()
        {
            arrivals.Clear();
            previousTag = 0;
            initialized = false;
            last = 0;
        }

        public void Observe(long tag, double elapsedSeconds)
        {
            if (!initialized)
            {
                initialized = true;
                previousTag = tag;
                return;
            }
            if (tag <= 0 || tag == previousTag) return;
            previousTag = tag;
            arrivals.Enqueue(elapsedSeconds);
            last = elapsedSeconds;
        }

        public double? Measure(double elapsedSeconds)
        {
            while (arrivals.TryPeek(out double first) && elapsedSeconds - first > WindowSeconds)
                arrivals.Dequeue();
            if (arrivals.Count < 2) return null;
            double span = last - arrivals.Peek();
            return span >= MinimumSpanSeconds ? (arrivals.Count - 1) / span : null;
        }
    }
}
