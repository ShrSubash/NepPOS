using NepPOS.Application.Support;
using Xunit;

namespace NepPOS.Application.Tests.SupportTesting;

public class SupportRulesTests
{
    [Fact]
    public void A_report_needs_a_subject_and_a_real_message()
    {
        Assert.NotNull(SupportRules.Problem(new SupportReport("", "The printer stopped", "Other", null, null)));
        Assert.NotNull(SupportRules.Problem(new SupportReport("Printer", "broken", "Other", null, null)));
        Assert.Null(SupportRules.Problem(new SupportReport("Printer", "The receipt printer stopped after lunch", "Other", null, null)));
    }

    [Fact]
    public void Only_warnings_and_errors_with_their_exception_lines_are_kept()
    {
        var log = new[]
        {
            "2027-01-01 09:00:00.000 +11:00 [INF] Sale saved",
            "2027-01-01 09:01:00.000 +11:00 [ERR] Hardware: print receipt failed",
            "System.IO.IOException: The printer is offline",
            "   at RawPrinterQueue.Send()",
            "2027-01-01 09:02:00.000 +11:00 [INF] Heartbeat OK",
            "2027-01-01 09:03:00.000 +11:00 [WRN] Head Office didn't answer"
        };
        var problems = SupportRules.RecentProblems(log);
        Assert.Equal(4, problems.Count);
        Assert.Contains("[ERR]", problems[0]);
        Assert.Contains("printer is offline", problems[1]);
        Assert.Contains("[WRN]", problems[3]);
    }

    [Fact]
    public void Card_numbers_never_leave_the_till()
    {
        Assert.DoesNotContain("4111", SupportRules.Clean("[ERR] card 4111 1111 1111 1111 declined"));
        Assert.Contains("Invoice 1023", SupportRules.Clean("[ERR] Invoice 1023 failed"));
    }

    [Fact]
    public void Details_say_where_which_version_and_who()
    {
        var details = SupportRules.Details("STORE-001", "REG-002", "1.2.3", "Retail", "Sita Rai", "Cashier",
            new DateTime(2027, 1, 1, 9, 30, 0), Array.Empty<string>());
        Assert.Contains("STORE-001", details);
        Assert.Contains("REG-002", details);
        Assert.Contains("1.2.3", details);
        Assert.Contains("Sita Rai (Cashier)", details);
        Assert.Contains("No warnings or errors", details);
    }
}
