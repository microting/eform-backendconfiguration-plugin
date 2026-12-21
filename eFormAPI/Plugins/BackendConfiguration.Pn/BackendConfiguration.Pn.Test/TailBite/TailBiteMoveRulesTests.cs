#nullable enable
using System.Collections.Generic;
using System.Linq;
using BackendConfiguration.Pn.Services.TailBite;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.TailBite;

/// <summary>The three refusals of a Halebid move, with the messages they had inside the setup service.</summary>
[TestFixture]
public class TailBiteMoveRulesTests
{
    // Tree: 1 root (depth 0) > 2 Stald A (1) > 3 Sektion 4 (2) > 4 Sti 309, 5 Sti 310 (3)
    //                        > 6 Stald B (1) > 7 Sti 501 (2)
    private static readonly Dictionary<int, EvalLocation> Tree = new()
    {
        [1] = new(1, null), [2] = new(2, 1), [3] = new(3, 2), [4] = new(4, 3), [5] = new(5, 3),
        [6] = new(6, 1), [7] = new(7, 6)
    };

    private static EvaluationSnapshot Snap(params EvalRule[] rules) => new(Tree, rules.ToList(), [], []);

    private static EvalRule Rule(int locationId, int countDepth) => new(100, 1, locationId, 5, null, 7, countDepth);

    [Test]
    public void Check_MoveUnderItself_Refused()
    {
        var e = Assert.Throws<TailBiteValidationException>(() => TailBiteMoveRules.Check(Snap(), [], 2, 4));
        Assert.That(e!.Message, Is.EqualTo("A location cannot be moved under itself."));
        Assert.Throws<TailBiteValidationException>(() => TailBiteMoveRules.Check(Snap(), [], 2, 2));
    }

    [Test]
    public void Check_OpenOutbreakInvolved_Refused()
    {
        const string message = "A location with an open outbreak, or inside one, cannot be moved. Close the outbreak first.";
        // An outbreak on Sektion 4: moving its stable, moving a pen out of it, and moving a pen into it.
        var open = new List<OpenOutbreakRef> { new(3, 100, 1) };
        foreach (var (location, newParent) in new[] { (2, 6), (4, 6), (7, 3) })
        {
            var e = Assert.Throws<TailBiteConflictException>(() => TailBiteMoveRules.Check(Snap(), open, location, newParent));
            Assert.That(e!.Message, Is.EqualTo(message), $"{location} -> {newParent}");
        }
    }

    [Test]
    public void Check_RuleWouldSumAboveItself_Refused()
    {
        // A rule on Sti 501 (depth 2) summing at depth 2; moving Sti 501 under Sektion 4 puts it at depth 3.
        var e = Assert.Throws<TailBiteConflictException>(() => TailBiteMoveRules.Check(Snap(Rule(7, 2)), [], 7, 3));
        Assert.That(e!.Message, Is.EqualTo(
            "A rule under this location would sum above its own location after the move. Raise the rule's count depth first."));
    }

    [Test]
    public void Check_LegalMove_Passes()
    {
        Assert.DoesNotThrow(() => TailBiteMoveRules.Check(Snap(Rule(7, 3)), [], 7, 3));
        Assert.DoesNotThrow(() => TailBiteMoveRules.Check(Snap(Rule(1, 1)), [new(3, 100, 1)], 7, 2));
        Assert.DoesNotThrow(() => TailBiteMoveRules.Check(Snap(), [], 4, 1));
    }
}
