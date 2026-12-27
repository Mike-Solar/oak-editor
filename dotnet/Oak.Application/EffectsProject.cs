using System.Text;
namespace Oak.Application;

public sealed partial class ProjectDocument
{
    public string EffectsSnapshot => session.EffectsSnapshot();
    public void EditEffects(string expected, string json)
    {
        if (expected != EffectsSnapshot) throw new InvalidOperationException("Composition changed. Reload before editing.");
        var value = Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
        if (value != expected) Change(() => session.SetEffectsSnapshot(value));
    }
}
