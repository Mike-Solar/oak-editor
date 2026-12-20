using Quercus;

namespace Oak.Application;

public sealed partial class ProjectDocument
{
    public void NewFolder(string name) => Change(() => session.CreateFolder(name));
    public void CopyTimeline(ulong sequence, ulong[] ids) => session.CopyTimeline(sequence, ids);
    public void PasteTimeline(ulong sequence, long frame, bool insert) =>
        Change(() => session.PasteTimeline(sequence, frame, insert));
    public void ClipCommand(ulong sequence, ulong[] ids, EditOperation op, string name = "", double speed = 1) =>
        Change(() => session.ClipCommand(sequence, ids, op, name, speed));
    public void RemoveTrack(ulong sequence, ulong id) => Change(() => session.RemoveTrack(sequence, id));
    public void RemoveEmptyTrack(ulong sequence, ulong id) => Change(() => session.RemoveEmptyTrack(sequence, id));
    public void DeleteRange(ulong sequence, long start, long end, bool ripple) =>
        Change(() => session.DeleteRange(sequence, start, end, ripple));
    public IReadOnlyList<(Rational Time, string Label)> Markers(ulong sequence) => session.Markers(sequence);
    public void Marker(ulong sequence, Rational time, string? name) => Change(() => session.Marker(sequence, time, name));
    public (Rational Start, Rational End)? WorkArea(ulong sequence) => session.WorkArea(sequence);
    public void WorkArea(ulong sequence, Rational start, Rational end, bool enabled) =>
        Change(() => session.WorkArea(sequence, start, end, enabled));
}
