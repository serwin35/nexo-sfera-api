using NexoSferaApi.Helpers;
using Xunit;

namespace NexoSferaApi.PortableTests
{
    public sealed class SdkRejectionTests
    {
        public static TheoryData<Exception> Refusals => new()
        {
            new ArgumentException("the value is too long"),
            new InvalidOperationException("the value is too long"),
            new NotSupportedException("the value is too long"),
            new FormatException("the value is too long"),
            new InsERT.Moria.Numeracja.RefusalStandIn("the value is too long"),
        };

        public static TheoryData<Exception> TechnicalErrors => new()
        {
            new Exception("LEAK-MARKER"),
            new IOException("LEAK-MARKER"),
            new UnauthorizedAccessException("LEAK-MARKER"),
            new AggregateException("LEAK-MARKER", new ArgumentException("inner")),
            new InsERT.Mox.DataAccess.DataAccessStandIn("LEAK-MARKER"),
            new InsERT.Moria.Dokumenty.DerivedDataAccessStandIn("LEAK-MARKER"),
            new InsERT.Moria.Narzedzia.SqlHelpers.DataReaderStandIn("LEAK-MARKER"),
        };

        /// <summary>Allowed types with a database text, as Entity Framework throws for a column of another type.</summary>
        public static TheoryData<Exception> DatabaseErrors => new()
        {
            new InvalidOperationException("LEAK-MARKER") { Source = "InsERT.Mox.EntityFramework.Core" },
            new InvalidOperationException("LEAK-MARKER") { Source = "System.Data.SqlClient" },
            new ArgumentException("LEAK-MARKER") { Source = "Microsoft.Data.SqlClient" },
            new ObjectDisposedException("LEAK-MARKER"),
        };

        [Theory]
        [MemberData(nameof(Refusals))]
        public void ARefusalKeepsItsText(Exception refusal)
        {
            var logs = new CapturedLogs();

            Assert.Equal("the value is too long", SdkRejection.Text(refusal));
            Assert.Equal("the value is too long", SdkRejection.Text(refusal, logs.CreateLogger("helper"), "Setting the name"));
            Assert.Empty(logs.Entries);
        }

        [Theory]
        [MemberData(nameof(TechnicalErrors))]
        public void ATechnicalErrorStaysInTheLog(Exception error)
        {
            var logs = new CapturedLogs();

            Assert.Equal(SdkRejection.Unnamed, SdkRejection.Text(error));

            var text = SdkRejection.Text(error, logs.CreateLogger("helper"), "Setting the name");
            Assert.StartsWith(ServerError.Text(string.Empty), text, StringComparison.Ordinal);
            Assert.Same(error, logs.Error.Exception);
            Assert.EndsWith(text[ServerError.Text(string.Empty).Length..], logs.Error.Text, StringComparison.Ordinal);
        }

        [Theory]
        [MemberData(nameof(DatabaseErrors))]
        public void ADatabaseErrorIsNotARefusalWhereAnythingIsCaught(Exception error)
        {
            var logs = new CapturedLogs();

            Assert.DoesNotContain("LEAK-MARKER", SdkRejection.Text(error, logs.CreateLogger("helper"), "Filling the invoice"), StringComparison.Ordinal);
            Assert.Same(error, logs.Error.Exception);
        }

        /// <summary>A rule of the SDK throws the same types from its own assemblies.</summary>
        [Fact]
        public void ARuleOfTheSdkKeepsItsText()
        {
            var rule = new InvalidOperationException("the field is read-only") { Source = "InsERT.Moria.Logistyka" };

            Assert.Equal("the field is read-only", SdkRejection.Text(rule, new CapturedLogs().CreateLogger("helper"), "Setting the date"));
        }

        [Fact]
        public void ARefusalIsOneLineOfAtMost300Characters()
        {
            Assert.Equal("first second third", SdkRejection.Text(new ArgumentException(" first\r\n  second\n\tthird ")));
            Assert.Equal(new string('x', SdkRejection.MaxLength), SdkRejection.Text(new ArgumentException(new string('x', 301))));
        }
    }
}

namespace InsERT.Moria.Numeracja
{
    /// <summary>In the namespace of the SDK's refusals, which mostly derive from Exception directly.</summary>
    public sealed class RefusalStandIn(string message) : Exception(message);
}

namespace InsERT.Mox.DataAccess
{
    /// <summary>In the namespace of the SDK's database errors.</summary>
    public class DataAccessStandIn(string message) : Exception(message);
}

namespace InsERT.Moria.Narzedzia.SqlHelpers
{
    public sealed class DataReaderStandIn(string message) : Exception(message);
}

namespace InsERT.Moria.Dokumenty
{
    public sealed class DerivedDataAccessStandIn(string message) : InsERT.Mox.DataAccess.DataAccessStandIn(message);
}
