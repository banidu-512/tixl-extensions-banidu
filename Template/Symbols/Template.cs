using System.Numerics;
using T3.Core.Operator;
using T3.Core.Operator.Attributes;
using T3.Core.Operator.Slots;

namespace Banidu.Template;

/// <summary>
/// A minimal extension operator: one input, one output and an evaluation that runs while the
/// operator is visible. Replace it with your own.
/// </summary>
[Guid("0c7f5dc0-d5cc-402c-8f90-7ea882dfd5c7")]
internal sealed class Template : Instance<Template>
{
    [Input(Guid = "5f0f2c3a-9d1e-4b7a-8c6d-2e4f6a8b0c1d")]
    public readonly InputSlot<float> Value = new();

    [Output(Guid = "a7f1e2d3-c4b5-6a79-8f0e-1d2c3b4a5f60")]
    public readonly Slot<float> Doubled = new();

    public Template()
    {
        Doubled.UpdateAction = Update;
    }

    private void Update(EvaluationContext context)
    {
        Doubled.Value = Value.GetValue(context) * 2f;
    }
}
