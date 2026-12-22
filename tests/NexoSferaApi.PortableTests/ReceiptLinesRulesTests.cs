using System.Text.Json;
using NexoSferaApi.Helpers;
using NexoSferaApi.Models.Requests;
using Xunit;
using Rules = NexoSferaApi.Helpers.ReceiptLinesRules;

namespace NexoSferaApi.PortableTests
{
    /// <summary>
    /// <c>PUT /api/warehouse-documents/{id}/receipt-lines</c> rules, on the two receipts it was built for: PZ MG/2026/09/82
    /// (one line, 4 x DMSZEKM00434 at 30.00, 3 issued on RW MG/2026/09/22) and PZ MG/2026/11/98 (two untaken lines).
    /// </summary>
    public sealed class ReceiptLinesRulesTests
    {
        private const string Name = "PZ MG/2026/09/82 (114778)";

        private static Rules.LineFacts Line(int id, decimal quantity, decimal price, decimal taken = 0m, string symbol = "DMSZEKM00434",
            decimal? baseQuantity = null, decimal discount = 0m, int realization = 0, int issues = 0) =>
            new(id, 1, 10, symbol, quantity, baseQuantity ?? quantity, "szt.", "23", price, discount, 0m,
                Math.Round(quantity * price, 2), Math.Round(quantity * price * 1.23m, 2), taken, issues, realization);

        private static Rules.LineFacts Hammers(decimal taken) => Line(141851, 4m, 30.00m, taken, issues: taken > 0 ? 1 : 0);

        private static ReceiptLineOperation Change(int lineId, decimal? quantity = null, decimal? price = null) =>
            new() { Op = "change", LineId = lineId, Quantity = quantity, PriceNet = price };

        private static ReceiptLineOperation Remove(int lineId) => new() { Op = "remove", LineId = lineId };

        private static ReceiptLineOperation Add(string symbol, decimal quantity, decimal price, string? unit = null) =>
            new() { Op = "add", ProductSymbol = symbol, Quantity = quantity, PriceNet = price, Unit = unit };

        private static ReceiptLinesRequest Save(params ReceiptLineOperation[] operations) => new()
        {
            ExpectedNumber = "PZ MG/2026/09/82",
            ExpectedLines = new List<ReceiptLineSnapshot>
            {
                new() { LineId = 141851, ProductSymbol = "DMSZEKM00434", Quantity = 4m, PriceNet = 30.00m },
            },
            Operations = operations.ToList(),
        };

        private static Dictionary<string, JsonElement> Field(string name) =>
            new() { [name] = JsonDocument.Parse("1").RootElement };

        private static Rules.DocumentFacts Document(
            IReadOnlyList<Rules.Linked>? links = null, IReadOnlyList<Rules.Linked>? corrections = null, string currency = "PLN",
            bool gross = false, byte? booking = null, int? payments = 0, int? settlements = 0) =>
            new(114778, "PZ", "PZ MG/2026/09/82", false, currency, gross, booking, booking is 3 or 4 or 5,
                corrections ?? Array.Empty<Rules.Linked>(), links ?? Array.Empty<Rules.Linked>(), payments, settlements);

        [Fact]
        public void Save_needs_the_expected_number_and_lines()
        {
            var errors = Rules.CheckRequest(new ReceiptLinesRequest { Operations = new() { Change(141851, 1m) } });

            Assert.Contains(errors, e => e.StartsWith("expectedNumber: required to save", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.StartsWith("expectedLines: required to save", StringComparison.Ordinal));
        }

        [Fact]
        public void Validate_only_may_leave_out_the_expected_number_and_lines()
        {
            var errors = Rules.CheckRequest(new ReceiptLinesRequest { ValidateOnly = true, Operations = new() { Change(141851, 1m, 31.22m) } });

            Assert.Empty(errors);
        }

        [Fact]
        public void Unknown_fields_are_refused_at_every_level()
        {
            var request = Save(Change(141851, 1m));
            request.UnknownFields = Field("apply");
            request.Operations![0].UnknownFields = Field("valueNet");
            request.ExpectedLines![0].UnknownFields = Field("unit");

            var errors = Rules.CheckRequest(request);

            Assert.Contains(errors, e => e.StartsWith("apply: not applied by this endpoint", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.StartsWith("operations[0].valueNet: not applied by this endpoint", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.StartsWith("expectedLines[0].unit: not applied by this endpoint", StringComparison.Ordinal));
        }

        [Theory]
        [InlineData(31.225, "more than 2 decimals")]
        [InlineData(0, "must be above 0")]
        [InlineData(-1, "must be above 0")]
        public void A_price_needs_at_most_two_decimals_and_must_be_positive(decimal price, string reason)
        {
            var errors = Rules.CheckRequest(Save(Change(141851, price: price)));

            Assert.Contains(errors, e => e.StartsWith("operations[0].priceNet", StringComparison.Ordinal) && e.Contains(reason, StringComparison.Ordinal));
        }

        [Fact]
        public void A_price_with_trailing_zeros_is_two_decimals()
        {
            Assert.Empty(Rules.CheckRequest(Save(Change(141851, price: 31.2200m))));
        }

        [Fact]
        public void A_zero_quantity_is_a_removal()
        {
            var errors = Rules.CheckRequest(Save(Change(141851, 0m)));

            Assert.Contains(errors, e => e.Contains("a line is taken off with op remove", StringComparison.Ordinal));
        }

        [Fact]
        public void Each_line_is_named_by_one_operation()
        {
            var errors = Rules.CheckRequest(Save(Change(141851, 1m), Remove(141851)));

            Assert.Contains("operations[1].lineId: line 141851 is already named by operations[0]; one operation per line.", errors);
        }

        [Fact]
        public void Operations_are_checked_by_kind()
        {
            var errors = Rules.CheckRequest(Save(
                Change(141851),
                new ReceiptLineOperation { Op = "remove", LineId = 7, Quantity = 1m },
                new ReceiptLineOperation { Op = "add", LineId = 9, ProductSymbol = "X", ProductId = 3, Quantity = 1m, PriceNet = 1m },
                new ReceiptLineOperation { Op = "move", LineId = 8 },
                new ReceiptLineOperation()));

            Assert.Contains("operations[0]: change needs quantity, priceNet or both.", errors);
            Assert.Contains("operations[1].quantity: remove takes the whole line.", errors);
            Assert.Contains("operations[2].lineId: a new line has no id yet.", errors);
            Assert.Contains("operations[2].productSymbol: add needs exactly one of productSymbol and productId.", errors);
            Assert.Contains(errors, e => e.StartsWith("operations[3].op: \"move\" is not an operation", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.StartsWith("operations[4].op: required", StringComparison.Ordinal));
        }

        [Fact]
        public void An_empty_or_oversized_list_is_refused()
        {
            Assert.Contains(Rules.CheckRequest(new ReceiptLinesRequest { ValidateOnly = true }), e => e.StartsWith("operations: required", StringComparison.Ordinal));
            var many = Enumerable.Range(1, Rules.MaxOperations + 1).Select(i => Change(i, 1m)).ToArray();
            Assert.Contains("operations: at most 200.", Rules.CheckRequest(Save(many)));
        }

        [Theory]
        [InlineData("PZ MG/2026/09/82")]
        [InlineData(" pz mg/2026/09/82 ")]
        [InlineData("PZMG/2026/09/82")]
        public void The_number_compares_without_case_and_spaces(string expected)
        {
            Assert.Null(Rules.CheckExpectedNumber(expected, 114778, "PZ MG/2026/09/82"));
        }

        [Fact]
        public void Another_number_is_a_conflict()
        {
            Assert.NotNull(Rules.CheckExpectedNumber("PZ MG/2026/9/82", 114778, "PZ MG/2026/09/82"));
            Assert.NotNull(Rules.CheckExpectedNumber("PZ MG/2026/09/83", 114778, "PZ MG/2026/09/82"));
        }

        [Fact]
        public void Expected_lines_must_be_every_line_as_it_is()
        {
            var lines = new[] { Hammers(3m), Line(141852, 1m, 10.15m, symbol: "DMSPIST001") };
            var expected = new List<ReceiptLineSnapshot>
            {
                new() { LineId = 141851, ProductSymbol = "DMSZEKM00434", Quantity = 4m, PriceNet = 31.22m },
                new() { LineId = 999, ProductSymbol = "X", Quantity = 1m, PriceNet = 1m },
            };

            var errors = Rules.CheckExpectedLines(expected, lines, Name);

            Assert.Equal(3, errors.Count);
            Assert.Contains(errors, e => e.StartsWith("expectedLines: line 141851 is", StringComparison.Ordinal));
            Assert.Contains($"expectedLines: {Name} has no line 999.", errors);
            Assert.Contains(errors, e => e.StartsWith("expectedLines: line 141852", StringComparison.Ordinal) && e.Contains("not in the request", StringComparison.Ordinal));
            Assert.Empty(Rules.CheckExpectedLines(Save().ExpectedLines, new[] { Hammers(3m) }, Name));
        }

        [Fact]
        public void A_receipt_realized_by_an_invoice_is_refused()
        {
            var invoice = new Rules.Linked(5, "FZ", "FZ 2026/09/1", "realized-by", Rules.LinkKind.Invoice);

            var errors = Rules.CheckDocument(Document(links: new[] { invoice }));

            Assert.Single(errors);
            Assert.Contains("FZ 2026/09/1 (5, realized-by)", errors[0], StringComparison.Ordinal);
            Assert.Contains("KFZ", errors[0], StringComparison.Ordinal);
        }

        [Fact]
        public void A_receipt_with_a_correction_is_refused_and_a_hidden_one_is_not_named()
        {
            var hidden = new Rules.Linked(7, "KPZ", "KPZ MG/2026/10/1", "correction", Rules.LinkKind.Other, Visible: false);

            var errors = Rules.CheckDocument(Document(corrections: new[] { hidden }));

            Assert.Single(errors);
            Assert.DoesNotContain("KPZ MG/2026/10/1", errors[0], StringComparison.Ordinal);
            Assert.Contains("a document in another branch", errors[0], StringComparison.Ordinal);
        }

        [Fact]
        public void Associations_do_not_refuse()
        {
            var association = new Rules.Linked(8, "RW", "RW MG/2026/09/22", "associates", Rules.LinkKind.Other);

            Assert.Empty(Rules.CheckDocument(Document(links: new[] { association })));
        }

        [Fact]
        public void State_currency_booking_payments_and_unreadable_links_refuse()
        {
            Assert.NotEmpty(Rules.CheckDocument(Document(currency: "EUR")));
            Assert.NotEmpty(Rules.CheckDocument(Document(gross: true)));
            Assert.NotEmpty(Rules.CheckDocument(Document(booking: 5)));
            Assert.Empty(Rules.CheckDocument(Document(booking: 1)));
            Assert.NotEmpty(Rules.CheckDocument(Document(payments: 1)));
            Assert.NotEmpty(Rules.CheckDocument(Document(payments: null)));
            Assert.NotEmpty(Rules.CheckDocument(Document() with { Links = null }));
            Assert.NotEmpty(Rules.CheckDocument(Document(links: new[] { new Rules.Linked(9, "ZD", "ZD 1", "realizes", Rules.LinkKind.Realization) })));
        }

        [Fact]
        public void Placeholder_with_issues_keeps_its_price_and_cannot_go_below_what_was_issued()
        {
            // PZ 09/82 as it is: 3 of 4 issued on RW 09/22.
            var (plan, errors) = Rules.MakePlan(new[] { Change(141851, 1m, 31.22m) }, new[] { Hammers(3m) }, Name);

            Assert.Empty(plan.Changes);
            Assert.Equal(2, errors.Count);
            Assert.Contains(errors, e => e.Contains("the price of line 141851", StringComparison.Ordinal) && e.Contains("lot-swap", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.Contains("cannot go down to 1", StringComparison.Ordinal) && e.Contains("3 of it", StringComparison.Ordinal));
        }

        [Fact]
        public void Placeholder_after_its_issues_moved_becomes_the_real_line()
        {
            // After POST /api/inventory/lot-swap moved the 3 issued to the new PZ: nothing is taken from line 141851.
            var (plan, errors) = Rules.MakePlan(new[] { Change(141851, 1m, 31.22m) }, new[] { Hammers(0m) }, Name);

            Assert.Empty(errors);
            var change = Assert.Single(plan.Changes);
            Assert.Equal(new Rules.PlannedChange(141851, 1m, 31.22m, true, true), change);
        }

        [Fact]
        public void Quantity_may_go_down_to_what_was_taken_with_the_price_unchanged()
        {
            var (plan, errors) = Rules.MakePlan(new[] { Change(141851, 3m) }, new[] { Hammers(3m) }, Name);

            Assert.Empty(errors);
            Assert.Equal(new Rules.PlannedChange(141851, 3m, 30.00m, true, false), Assert.Single(plan.Changes));
        }

        [Fact]
        public void Taken_is_compared_in_the_base_unit()
        {
            // 2 packages of 10 (20 in the base unit), 15 taken: 1 package (10) is below it, 2 is the same quantity.
            var line = Line(1, 2m, 50m, taken: 15m, baseQuantity: 20m);

            var (_, errors) = Rules.MakePlan(new[] { Change(1, 1m) }, new[] { line }, Name);

            Assert.Contains(errors, e => e.Contains("cannot go down to 1 (10 in the base unit)", StringComparison.Ordinal));
            Assert.Empty(Rules.MakePlan(new[] { Change(1, 1.5m) }, new[] { line }, Name).Errors);
        }

        [Fact]
        public void A_line_with_anything_taken_is_not_removed()
        {
            var (plan, errors) = Rules.MakePlan(new[] { Remove(141851) }, new[] { Hammers(3m), Line(2, 1m, 1m) }, Name);

            Assert.Empty(plan.Removed);
            Assert.Contains(errors, e => e.Contains("cannot be removed", StringComparison.Ordinal) && e.Contains("Nie można usunąć przyjęcia z rozchodami", StringComparison.Ordinal));
        }

        [Fact]
        public void Unknown_unreadable_realized_and_unchanged_lines_are_refused()
        {
            var lines = new[] { Line(1, 1m, 1m), Line(2, 1m, 1m, realization: 1), Line(3, 1m, 1m) with { Taken = null } };

            var (_, errors) = Rules.MakePlan(new[] { Change(9, 2m), Change(1, 1m, 1m), Change(2, 2m), Change(3, 2m) }, lines, Name);

            Assert.Contains($"operations[0].lineId: {Name} has no line 9.", errors);
            Assert.Contains(errors, e => e.StartsWith("operations[1]:", StringComparison.Ordinal) && e.Contains("nothing would change", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.StartsWith("operations[2]:", StringComparison.Ordinal) && e.Contains("realizes or is realized", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.StartsWith("operations[3]:", StringComparison.Ordinal) && e.Contains("could not be read", StringComparison.Ordinal));
        }

        [Fact]
        public void A_discounted_line_keeps_its_price()
        {
            var (_, errors) = Rules.MakePlan(new[] { Change(1, price: 2m) }, new[] { Line(1, 1m, 1m, discount: 5m) }, Name);

            Assert.Contains(errors, e => e.Contains("has a discount", StringComparison.Ordinal));
        }

        [Fact]
        public void The_redundant_receipt_is_rebuilt_with_other_lines()
        {
            // PZ 11/98: two untaken Strauss lines go, the delivery's lines come in.
            var lines = new[] { Line(146476, 9m, 269.11m, symbol: "DMSZEKM00240"), Line(146477, 15m, 256.10m, symbol: "DMSZEKM00240") };
            var operations = new[] { Remove(146476), Remove(146477), Add("PHH0071", 10m, 41.50m), Add("PHH0072", 5m, 38.90m, "szt.") };

            var (plan, errors) = Rules.MakePlan(operations, lines, "PZ MG/2026/11/98 (116220)");

            Assert.Empty(errors);
            Assert.Equal(new[] { 146476, 146477 }, plan.Removed);
            Assert.Equal(new[] { 2, 3 }, plan.Adds.Select(a => a.Index));
            Assert.Equal("szt.", plan.Adds[1].Unit);
        }

        [Fact]
        public void A_receipt_is_not_emptied()
        {
            var (_, errors) = Rules.MakePlan(new[] { Remove(141851) }, new[] { Hammers(0m) }, Name);

            Assert.Contains(errors, e => e.Contains("without lines", StringComparison.Ordinal));
        }

        [Fact]
        public void The_product_of_a_new_line_must_be_a_stock_card_with_the_unit()
        {
            var add = new Rules.PlannedAdd(2, null, "PHH0071", 1m, 1m, "opak.");

            Assert.Contains(Rules.CheckProduct(add, null), e => e.Contains("not found", StringComparison.Ordinal));
            var errors = Rules.CheckProduct(add, new Rules.ProductFacts(1, "PHH0071", KeepsStock: false, InRecycleBin: true, Unit: null, Units: new[] { "szt." }));
            Assert.Equal(3, errors.Count);
            Assert.Contains(errors, e => e.Contains("has no unit 'opak.' (its units: szt.)", StringComparison.Ordinal));
            Assert.Empty(Rules.CheckProduct(add, new Rules.ProductFacts(1, "PHH0071", true, false, "opak.", new[] { "szt.", "opak." })));
        }

        private static Rules.LineState State(int? id, string symbol, decimal quantity, decimal price, string vat = "23") =>
            new(id, symbol, quantity, "szt.", vat, price, Math.Round(quantity * price, 2), Math.Round(quantity * price * 1.23m, 2));

        [Fact]
        public void Nexo_copy_must_hold_the_plan_exactly()
        {
            var before = new[] { Hammers(0m), Line(2, 1m, 5m, symbol: "B") };
            var operations = new[] { Change(141851, 1m, 31.22m), Add("DMSPIST001", 1m, 10.15m) };
            var (plan, _) = Rules.MakePlan(operations, before, Name);

            var good = new[] { State(2, "B", 1m, 5m), State(141851, "DMSZEKM00434", 1m, 31.22m), State(null, "DMSPIST001", 1m, 10.15m) };
            Assert.Empty(Rules.CheckResult(plan, before, good));

            var bad = new[] { State(2, "B", 1m, 5m, vat: "8"), State(141851, "DMSZEKM00434", 1m, 31.2m), State(null, "DMSPIST001", 1m, 10.15m), State(null, "KAUCJA", 1m, 1m) };
            var errors = Rules.CheckResult(plan, before, bad);
            Assert.Contains(errors, e => e.StartsWith("Line 2 would change", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.StartsWith("Nexo set the net price of line 141851 to 31.2", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.StartsWith("Expected 1 new line(s), Nexo holds 2", StringComparison.Ordinal));
        }

        [Fact]
        public void A_value_off_by_more_than_rounding_refuses()
        {
            var before = new[] { Hammers(0m) };
            var (plan, _) = Rules.MakePlan(new[] { Change(141851, 1m, 31.22m) }, before, Name);
            var after = new[] { State(141851, "DMSZEKM00434", 1m, 31.22m) with { ValueNet = 31.30m } };

            Assert.Contains(Rules.CheckResult(plan, before, after), e => e.Contains("values line 141851 at 31.3 net", StringComparison.Ordinal));
        }

        [Fact]
        public void The_saved_receipt_must_be_what_was_checked()
        {
            var planned = new[] { State(141851, "DMSZEKM00434", 1m, 31.22m), State(null, "DMSPIST001", 1m, 10.15m) };
            var saved = new[] { State(141851, "DMSZEKM00434", 1m, 31.22m), State(150001, "DMSPIST001", 1m, 10.15m) };

            Assert.Empty(Rules.CheckSaved(planned, 41.37m, 50.88m, saved, 41.37m, 50.88m, new[] { 141851 }));

            var lost = new[] { State(141851, "DMSZEKM00434", 4m, 30m) };
            var errors = Rules.CheckSaved(planned, 41.37m, 50.88m, lost, 120m, 147.6m, new[] { 141851 });
            Assert.Contains(errors, e => e.StartsWith("Line 141851 was checked as", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.StartsWith("The new line", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.StartsWith("Totals were checked", StringComparison.Ordinal));
        }

        [Fact]
        public void A_removed_line_still_saved_is_found()
        {
            var planned = new[] { State(1, "A", 1m, 1m) };
            var saved = new[] { State(1, "A", 1m, 1m), State(2, "B", 1m, 1m) };

            Assert.Contains(Rules.CheckSaved(planned, 1m, 1.23m, saved, 1m, 1.23m, new[] { 1, 2 }), e => e.Contains("was to be removed", StringComparison.Ordinal));
        }

        [Fact]
        public void Stock_taken_out_must_be_free_and_leave_reservations_covered()
        {
            var day = new DateTime(2026, 11, 30);

            Assert.Empty(Rules.CheckStock(new[] { new Rules.StockNeed("DMSZEKM00240", 24m, 24m, 30m, 0m) }, day));
            Assert.Contains(Rules.CheckStock(new[] { new Rules.StockNeed("DMSZEKM00240", 24m, 20m, 30m, 0m) }, day),
                e => e.Contains("only 20 is free (on 2026-11-30 20, now 30)", StringComparison.Ordinal));
            Assert.Contains(Rules.CheckStock(new[] { new Rules.StockNeed("DMSZEKM00240", 24m, 30m, 30m, 7m) }, day),
                e => e.Contains("7 reserved by quantity", StringComparison.Ordinal));
            Assert.Contains(Rules.CheckStock(new[] { new Rules.StockNeed("DMSZEKM00240", 24m, null, 30m, 0m) }, day),
                e => e.Contains("could not be read", StringComparison.Ordinal));
        }

        [Fact]
        public void The_net_total_must_be_the_sum_of_the_lines()
        {
            var lines = new[] { State(1, "A", 1m, 31.22m), State(null, "B", 1m, 10.15m) };

            Assert.Null(Rules.TotalError(41.37m, lines));
            Assert.NotNull(Rules.TotalError(41.38m, lines));
        }

        [Fact]
        public void The_header_must_not_move()
        {
            var before = new Rules.HeaderState("PZ MG/2026/09/82", new DateTime(2026, 9, 28), new DateTime(2026, 9, 28), "MG", 13, 42, "PLN");

            Assert.Empty(Rules.HeaderErrors(before, before));
            Assert.Single(Rules.HeaderErrors(before, before with { SupplierId = 43 }));
        }

        [Theory]
        [InlineData("PZ", null)]
        [InlineData("PW", "line-price")]
        [InlineData("FZ", "purchase-invoice-correction")]
        [InlineData("WZ", "only an external receipt (PZ)")]
        public void Only_a_pz_is_changed(string symbol, string? pointer)
        {
            var refusal = Rules.DocumentTypeRefusal(1, symbol);

            if (pointer == null)
            {
                Assert.Null(refusal);
            }
            else
            {
                Assert.Contains(pointer, refusal, StringComparison.Ordinal);
            }
        }
    }
}
