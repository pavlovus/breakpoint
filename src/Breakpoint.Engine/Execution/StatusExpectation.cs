namespace Breakpoint.Engine.Execution;

/// <summary>
/// When an answer counts as the step's expected one (FR-04 AC1): the exact status if the step sets one,
/// otherwise any 2xx or 3xx. Shared by the agent (classifying a response) and the report (naming errors).
/// </summary>
public static class StatusExpectation
{
    public static bool IsExpected(int? expectedStatus, int statusCode) =>
        expectedStatus is { } expected ? statusCode == expected : statusCode is >= 200 and < 400;
}
