using DentalLab.Domain.Orders;

namespace DentalLab.Domain.Tests.Orders;

/// <summary>The order lifecycle (T16, D005): the exact transition matrix and the edits each status allows.</summary>
public sealed class OrderLifecycleTests
{
    private const string P = OrderStatuses.Pending;
    private const string IP = OrderStatuses.InProgress;
    private const string R = OrderStatuses.Ready;
    private const string D = OrderStatuses.Delivered;
    private const string C = OrderStatuses.Cancelled;

    /// <summary>The allowed (from, to, operation) triples; every other combination is forbidden.</summary>
    private static readonly HashSet<(string From, string To, OrderOperation Operation)> Allowed =
    [
        (P, IP, OrderOperation.ChangeStatus),
        (IP, R, OrderOperation.ChangeStatus),
        (R, IP, OrderOperation.ChangeStatus),
        (R, D, OrderOperation.ChangeStatus),
        (D, R, OrderOperation.Reopen),
        (P, C, OrderOperation.Cancel),
        (IP, C, OrderOperation.Cancel),
        (R, C, OrderOperation.Cancel),
    ];

    public static TheoryData<string, string, OrderOperation, bool> Matrix()
    {
        var data = new TheoryData<string, string, OrderOperation, bool>();
        foreach (var from in OrderStatuses.All)
        {
            foreach (var to in OrderStatuses.All)
            {
                foreach (var operation in Enum.GetValues<OrderOperation>())
                {
                    data.Add(from, to, operation, Allowed.Contains((from, to, operation)));
                }
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Matrix))]
    public void EveryCombinationFollowsTheMatrix(string from, string to, OrderOperation operation, bool allowed) =>
        Assert.Equal(allowed, OrderLifecycle.IsAllowed(from, to, operation));

    [Fact]
    public void TheMatrixCoversExactlyTheD005Transitions()
    {
        Assert.Equal(75, Matrix().Count);
        Assert.Equal(Allowed.Count, OrderLifecycle.Transitions.Count);
        Assert.All(OrderLifecycle.Transitions, transition => Assert.Contains((transition.From, transition.To, transition.Operation), Allowed));
    }

    [Fact]
    public void NewOrdersArePending() => Assert.Equal(P, OrderStatuses.Initial);

    [Fact]
    public void CancelledIsTerminal() =>
        Assert.DoesNotContain(OrderLifecycle.Transitions, transition => transition.From == C);

    [Fact]
    public void NoTransitionReturnsToPendingOrStaysInPlace() =>
        Assert.DoesNotContain(OrderLifecycle.Transitions, transition => transition.To == P || transition.From == transition.To);

    [Fact]
    public void DeliveredLeavesOnlyThroughAnExplicitReopenToReady()
    {
        var fromDelivered = Assert.Single(OrderLifecycle.Transitions, transition => transition.From == D);
        Assert.Equal((R, OrderOperation.Reopen), (fromDelivered.To, fromDelivered.Operation));
    }

    [Fact]
    public void CancelAndReopenHaveFixedTargets()
    {
        Assert.Equal(C, OrderLifecycle.TargetOf(OrderOperation.Cancel));
        Assert.Equal(R, OrderLifecycle.TargetOf(OrderOperation.Reopen));
        Assert.Null(OrderLifecycle.TargetOf(OrderOperation.ChangeStatus));
    }

    [Theory]
    [InlineData(P, true, true)]
    [InlineData(IP, true, true)]
    [InlineData(R, true, true)]
    [InlineData(D, false, true)]
    [InlineData(C, false, false)]
    [InlineData("Unknown", false, false)]
    public void EditsAllowedPerStatus(string status, bool financial, bool details)
    {
        Assert.Equal(financial, OrderLifecycle.AllowsFinancialEdits(status));
        Assert.Equal(details, OrderLifecycle.AllowsEdits(status));
    }

    [Fact]
    public void UnknownStatusesNeverTransition()
    {
        Assert.False(OrderLifecycle.IsAllowed("Unknown", IP, OrderOperation.ChangeStatus));
        Assert.False(OrderLifecycle.IsAllowed(P, "pending", OrderOperation.ChangeStatus));
        Assert.False(OrderLifecycle.IsAllowed("pending", "inprogress", OrderOperation.ChangeStatus));
    }
}
