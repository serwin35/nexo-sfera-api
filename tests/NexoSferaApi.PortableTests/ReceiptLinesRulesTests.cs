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
                Math.Round(quantity * price, 2), Math.Round(quantity * price * 1.23m, 2), taken, issues, realization)
            {
                VatRate = 0.23m,
            };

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
            bool gross = false, byte? booking = null, int? payments = 0, int? settlements = 0, bool vat = true, bool amountToPay = true,
            byte? sent = null, Rules.TotalsMethod totals = Rules.TotalsMethod.Lines) =>
            new(114778, "PZ", "PZ MG/2026/09/82", false, currency, gross, booking, booking is 3 or 4 or 5,
                corrections ?? Array.Empty<Rules.Linked>(), links ?? Array.Empty<Rules.Linked>(), payments, settlements)
            {
                CalculatesVat = vat,
                CalculatesAmountToPay = amountToPay,
                BookingSendStatus = sent,
                Totals = totals,
            };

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
            new(id, symbol, quantity, "szt.", vat, price, Math.Round(quantity * price, 2), Math.Round(quantity * price * 1.23m, 2))
            {
                VatRate = 0.23m,
            };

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
        public void The_totals_and_the_amount_to_pay_must_follow_the_lines()
        {
            // 31.22 → 38.40 gross, 10.15 → 12.48 gross.
            var lines = new[] { State(1, "A", 1m, 31.22m), State(null, "B", 1m, 10.15m) };

            const Rules.TotalsMethod method = Rules.TotalsMethod.Lines;
            Assert.Empty(Rules.TotalErrors(method, 41.37m, 50.88m, 50.88m, lines));
            Assert.Contains(Rules.TotalErrors(method, 41.38m, 50.88m, 50.88m, lines), e => e.Contains("net total", StringComparison.Ordinal));
            Assert.Contains(Rules.TotalErrors(method, 41.37m, 50.89m, 50.89m, lines), e => e.Contains("gross total", StringComparison.Ordinal));
            Assert.Contains(Rules.TotalErrors(method, 41.37m, 50.88m, 41.37m, lines), e => e.Contains("amount to pay", StringComparison.Ordinal));
        }

        [Fact]
        public void The_gross_total_follows_the_document_s_method_per_rate()
        {
            // PZ MG/2026/12/107 (GET 22.12): 1095.25 → 1347.16 and 1343.20 → 1652.14 gross, 23%. The lines add up to 2999.30;
            // Nexo, summing per rate (OperacjePrzeliczaniaDokumentu.WStawkach_ID), has 2438.45 × 1.23 = 2999.29.
            var lines = new[] { State(164923, "RBPUDBS01375_42", 1m, 1095.25m), State(164924, "RBPUDRH01225", 4m, 335.80m) };
            Assert.Equal(2999.30m, lines.Sum(l => l.ValueGross));

            Assert.Empty(Rules.TotalErrors(Rules.TotalsMethod.PerRate, 2438.45m, 2999.29m, 2999.29m, lines));
            Assert.Contains(Rules.TotalErrors(Rules.TotalsMethod.PerRate, 2438.45m, 2999.30m, 2999.30m, lines),
                e => e.Contains("gross total", StringComparison.Ordinal) && e.Contains("2999.29", StringComparison.Ordinal));
            Assert.Empty(Rules.TotalErrors(Rules.TotalsMethod.Lines, 2438.45m, 2999.30m, 2999.30m, lines));
            Assert.Contains(Rules.TotalErrors(Rules.TotalsMethod.Lines, 2438.45m, 2999.29m, 2999.29m, lines),
                e => e.Contains("gross total", StringComparison.Ordinal));

            // A gross total that is simply wrong is refused either way.
            Assert.Contains(Rules.TotalErrors(Rules.TotalsMethod.PerRate, 2438.45m, 2999.50m, 2999.50m, lines),
                e => e.Contains("gross total", StringComparison.Ordinal));
            Assert.Contains(Rules.TotalErrors(Rules.TotalsMethod.Lines, 2438.45m, 2999.50m, 2999.50m, lines),
                e => e.Contains("gross total", StringComparison.Ordinal));
        }

        [Fact]
        public void Two_lines_of_ten_oh_two_differ_by_the_method()
        {
            // 10.02 × 1.23 = 12.3246 → 12.32 per line, 24.64 for both; per rate 20.04 × 1.23 = 24.6492 → 24.65.
            var lines = new[] { State(1, "A", 1m, 10.02m), State(2, "B", 1m, 10.02m) };

            Assert.Empty(Rules.TotalErrors(Rules.TotalsMethod.Lines, 20.04m, 24.64m, 24.64m, lines));
            Assert.Empty(Rules.TotalErrors(Rules.TotalsMethod.PerRate, 20.04m, 24.65m, 24.65m, lines));
            Assert.NotEmpty(Rules.TotalErrors(Rules.TotalsMethod.Lines, 20.04m, 24.65m, 24.65m, lines));
            Assert.NotEmpty(Rules.TotalErrors(Rules.TotalsMethod.PerRate, 20.04m, 24.64m, 24.64m, lines));
        }

        [Fact]
        public void Per_rate_sums_each_rate_apart()
        {
            // 10.02 at 23% twice → 24.65; 10.05 at 8% → 10.85 (10.854); 3.00 at 0% "zw" → 3.00.
            var lines = new[]
            {
                State(1, "A", 1m, 10.02m),
                State(2, "B", 1m, 10.02m),
                new Rules.LineState(3, "C", 1m, "szt.", "8", 10.05m, 10.05m, 10.85m) { VatRate = 0.08m },
                new Rules.LineState(4, "D", 1m, "szt.", "zw", 3.00m, 3.00m, 3.00m) { VatRate = 0m },
            };

            Assert.Empty(Rules.TotalErrors(Rules.TotalsMethod.PerRate, 33.09m, 38.50m, 38.50m, lines));
            Assert.NotEmpty(Rules.TotalErrors(Rules.TotalsMethod.PerRate, 33.09m, 38.49m, 38.49m, lines));
        }

        [Fact]
        public void An_unknown_totals_method_or_rate_refuses()
        {
            var lines = new[] { State(1, "A", 1m, 10.02m) };

            Assert.Contains(Rules.TotalErrors(Rules.TotalsMethod.Unknown, 10.02m, 12.32m, 12.32m, lines),
                e => e.Contains("OperacjePrzeliczaniaDokumentu", StringComparison.Ordinal));
            Assert.Contains(Rules.CheckDocument(Document(totals: Rules.TotalsMethod.Unknown)),
                e => e.Contains("OperacjePrzeliczaniaDokumentu", StringComparison.Ordinal));
            Assert.Empty(Rules.CheckDocument(Document(totals: Rules.TotalsMethod.PerRate)));
            Assert.NotEmpty(Rules.TotalErrors(Rules.TotalsMethod.PerRate, 10.02m, 12.32m, 12.32m,
                new[] { lines[0] with { VatRate = null } }));
        }

        [Fact]
        public void The_header_must_not_move()
        {
            var before = new Rules.HeaderState("PZ MG/2026/09/82", new DateTime(2026, 9, 28), new DateTime(2026, 9, 28), "MG", 13, 42, "PLN", true, true);

            Assert.Empty(Rules.HeaderErrors(before, before));
            Assert.Single(Rules.HeaderErrors(before, before with { SupplierId = 43 }));
            Assert.Single(Rules.HeaderErrors(before, before with { CalculatesVat = false }));
            Assert.Single(Rules.HeaderErrors(before, before with { CalculatesAmountToPay = false }));
            Assert.Single(Rules.HeaderErrors(before with { Totals = Rules.TotalsMethod.PerRate }, before with { Totals = Rules.TotalsMethod.Lines }));
        }

        [Theory]
        [InlineData("quantity")]
        [InlineData("priceNet")]
        public void A_huge_number_is_refused_not_thrown(string field)
        {
            var operation = field == "quantity" ? Change(141851, 7e27m) : Change(141851, price: 7e27m);

            var errors = Rules.CheckRequest(Save(operation, Add("PHH0071", 7e27m, 7e27m)));

            Assert.Contains(errors, e => e.StartsWith($"operations[0].{field}: at most", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.StartsWith("operations[1].quantity: at most", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.StartsWith("operations[1].priceNet: at most", StringComparison.Ordinal));
        }

        [Fact]
        public void Vat_and_the_amount_to_pay_must_be_calculated_by_nexo()
        {
            Assert.Empty(Rules.CheckDocument(Document()));
            Assert.Contains(Rules.CheckDocument(Document(vat: false)), e => e.Contains("WyliczVAT", StringComparison.Ordinal));
            Assert.Contains(Rules.CheckDocument(Document(amountToPay: false)), e => e.Contains("WyliczKwoteDoZaplaty", StringComparison.Ordinal));
        }

        [Fact]
        public void A_receipt_sent_to_the_accounting_office_is_refused()
        {
            Assert.Contains(Rules.CheckDocument(Document(sent: 2)), e => e.Contains("StatusWysylki", StringComparison.Ordinal));
            Assert.Empty(Rules.CheckDocument(Document(sent: 1)));
        }

        [Fact]
        public void A_trade_document_or_a_cost_added_refuses()
        {
            var internalInvoice = new Rules.Linked(11, "FW", "FW 2026/12/1", "related", Rules.LinkKind.Invoice);
            var carrier = new Rules.Linked(12, "FZ", "FZ 2026/12/7", Rules.CostAddedBy, Rules.LinkKind.CostLine);

            Assert.Contains(Rules.CheckDocument(Document(links: new[] { internalInvoice })), e => e.Contains("trade document", StringComparison.Ordinal));
            Assert.Contains(Rules.CheckDocument(Document(links: new[] { carrier })), e => e.Contains("FZ 2026/12/7 (12, cost-added-by)", StringComparison.Ordinal));
        }

        private static Rules.LinkCounts Counts(int related = 0, int corrections = 0, int payments = 0, int costsAdded = 0) =>
            new(0, related, 0, 0, 1, 0, 0, 0, 0, 0, costsAdded, corrections, payments, 0);

        [Fact]
        public void Nexo_copy_must_have_the_links_corrections_and_payments_read()
        {
            Assert.Empty(Rules.CheckCopyLinks(Counts(), Counts(), Name));
            Assert.Contains(Rules.CheckCopyLinks(Counts(), Counts(corrections: 1), Name), e => e.Contains("corrections (KPZ): 1 on Nexo's copy, 0 read", StringComparison.Ordinal));
            Assert.Contains(Rules.CheckCopyLinks(Counts(), Counts(payments: 1), Name), e => e.Contains("payments", StringComparison.Ordinal));
            Assert.Contains(Rules.CheckCopyLinks(Counts(), Counts(costsAdded: 1), Name), e => e.Contains("costs added", StringComparison.Ordinal));
            Assert.Contains(Rules.CheckCopyLinks(Counts(), null, Name), e => e.Contains("could not be read", StringComparison.Ordinal));
        }

        [Fact]
        public void A_discounted_line_is_refused_for_a_quantity_change_too()
        {
            var (plan, errors) = Rules.MakePlan(new[] { Change(1, 2m) }, new[] { Line(1, 1m, 1m, discount: 5m) }, Name);

            Assert.Empty(plan.Changes);
            Assert.Contains(errors, e => e.Contains("has a discount", StringComparison.Ordinal));
        }

        [Fact]
        public void Nexo_gross_must_follow_the_net_value_and_the_rate()
        {
            var before = new[] { Hammers(0m) };
            var (plan, _) = Rules.MakePlan(new[] { Change(141851, 1m, 31.22m) }, before, Name);

            Assert.Empty(Rules.CheckResult(plan, before, new[] { State(141851, "DMSZEKM00434", 1m, 31.22m) }));
            Assert.Contains(Rules.CheckResult(plan, before, new[] { State(141851, "DMSZEKM00434", 1m, 31.22m) with { ValueGross = 38.41m } }),
                e => e.Contains("38.41 gross", StringComparison.Ordinal) && e.Contains("38.4", StringComparison.Ordinal));
            Assert.Contains(Rules.CheckResult(plan, before, new[] { State(141851, "DMSZEKM00434", 1m, 31.22m) with { VatRate = null } }),
                e => e.Contains("VAT rate", StringComparison.Ordinal));
        }

        [Fact]
        public void Stock_taken_out_nets_what_the_change_adds_of_the_same_product()
        {
            // 10 of A lowered to 4 (6 out), 1 of B raised to 3 (2 in), A added 5 in the base unit, B added 9 packages.
            var lines = new[] { Line(1, 10m, 5m, symbol: "A") with { ProductId = 100 }, Line(2, 1m, 5m, symbol: "B") with { ProductId = 200 } };
            var operations = new[] { Change(1, 4m), Change(2, 3m), Add("A", 5m, 5m), Add("B", 9m, 5m, "opak.") };
            var (plan, errors) = Rules.MakePlan(operations, lines, Name);
            Assert.Empty(errors);
            plan = plan with
            {
                Adds = new[]
                {
                    plan.Adds[0] with { ProductId = 100, BaseQuantity = 5m },
                    plan.Adds[1] with { ProductId = 200, BaseQuantity = null },
                },
            };

            var out1 = Rules.StockTakenOut(plan, lines);

            Assert.Equal(1m, Assert.Single(out1, p => p.Key == 100).Value);
            Assert.DoesNotContain(200, out1.Keys);
        }

        private const int Lot = 500;
        private const int Receipt = 600;

        private static Rules.StockRecord Rec(string kind, int id, int line, decimal quantity, decimal? cost = null, int? document = null,
            int? order = null, bool visible = true, bool isReturn = false, string warehouse = "MG") =>
            new(kind, id, line, kind == Rules.StockLot ? id : Lot, kind is "issue" or "reservation" ? Receipt : kind == Rules.StockReceipt ? id : null,
                quantity, new DateTime(2026, 9, 28), kind is "receipt" or "issue" or "reservation" ? warehouse : null, document,
                document == null ? null : $"RW MG/2026/09/{document}", cost)
            {
                IssuerVisible = visible,
                Order = order,
                Return = isReturn,
            };

        // PZ 09/82 line 141851: lot, receipt of 4, cost 4 for 120.00, 3 issued on RW 09/22 (document 22).
        private static List<Rules.StockRecord> Hammers0982(decimal received = 4m, decimal costQuantity = 4m, decimal cost = 120m) => new()
        {
            Rec(Rules.StockLot, Lot, 141851, received),
            Rec(Rules.StockReceipt, Receipt, 141851, received),
            Rec(Rules.StockIssue, 129474, 141851, 3m, cost: 90m, document: 22),
            Rec(Rules.StockCost, 700, 141851, costQuantity, cost: cost, order: 0),
        };

        [Fact]
        public void Stock_of_a_changed_line_must_match_it_before_anything_is_opened()
        {
            var lines = new[] { Hammers(3m) };
            var (plan, _) = Rules.MakePlan(new[] { Change(141851, 3m) }, lines, Name);

            Assert.Empty(Rules.CheckStockBefore(plan, lines, Hammers0982()));
            Assert.Contains(Rules.CheckStockBefore(plan, lines, Hammers0982(received: 5m)), e => e.Contains("receipts bring in 5", StringComparison.Ordinal));
            Assert.Contains(Rules.CheckStockBefore(plan, lines, Hammers0982(cost: 119m)), e => e.Contains("warehouse cost 119", StringComparison.Ordinal));
            var extra = Hammers0982();
            extra.Add(Rec(Rules.StockExtraCost, 900, 141851, 0m, cost: 12m));
            Assert.Contains(Rules.CheckStockBefore(plan, lines, extra), e => e.Contains("cost added", StringComparison.Ordinal));
        }

        private static Rules.SavedLine Saved(int id, decimal baseQuantity, decimal valueNet) => new(id, baseQuantity, valueNet);

        [Fact]
        public void Stock_after_the_save_follows_the_plan_and_keeps_every_issue()
        {
            // 4 → 3 at 30.00 with 3 issued: receipt 3, cost 3 for 90.00, the issue as it was.
            var lines = new[] { Hammers(3m) };
            var (plan, _) = Rules.MakePlan(new[] { Change(141851, 3m) }, lines, Name);
            var before = Hammers0982();
            var after = Hammers0982(received: 3m, costQuantity: 3m, cost: 90m);
            var saved = new[] { Saved(141851, 3m, 90m) };
            var ids = new[] { 141851 };

            var ok = Rules.CheckStockSaved(plan, before, after, saved, ids, Array.Empty<int>(), "MG");
            Assert.Empty(ok.Changed);
            Assert.Empty(ok.TakenMeanwhile);

            var wrongReceipt = Rules.CheckStockSaved(plan, before, Hammers0982(received: 4m, costQuantity: 3m, cost: 90m), saved, ids, Array.Empty<int>(), "MG");
            Assert.Contains(wrongReceipt.Changed, e => e.Contains("receipts bring in 4", StringComparison.Ordinal));

            var wrongCost = Rules.CheckStockSaved(plan, before, Hammers0982(received: 3m, costQuantity: 3m, cost: 120m), saved, ids, Array.Empty<int>(), "MG");
            Assert.Contains(wrongCost.Changed, e => e.Contains("warehouse cost 120", StringComparison.Ordinal));

            var issueMoved = after.Select(r => r.Kind == Rules.StockIssue ? r with { Cost = 93m } : r).ToList();
            Assert.Contains(Rules.CheckStockSaved(plan, before, issueMoved, saved, ids, Array.Empty<int>(), "MG").Changed,
                e => e.StartsWith("stock: (issue 129474", StringComparison.Ordinal) && e.Contains("is now", StringComparison.Ordinal));

            var issueGone = after.Where(r => r.Kind != Rules.StockIssue).ToList();
            Assert.Contains(Rules.CheckStockSaved(plan, before, issueGone, saved, ids, Array.Empty<int>(), "MG").Changed,
                e => e.Contains("is gone", StringComparison.Ordinal));
        }

        [Fact]
        public void Stock_after_the_save_names_a_parallel_issue_as_a_warning()
        {
            var lines = new[] { Hammers(3m) };
            var (plan, _) = Rules.MakePlan(new[] { Change(141851, 3m) }, lines, Name);
            var after = Hammers0982(received: 3m, costQuantity: 3m, cost: 90m);
            var parallel = after.Append(Rec(Rules.StockIssue, 129999, 141851, 0.5m, cost: 15m, document: 31)).ToList();

            var result = Rules.CheckStockSaved(plan, Hammers0982(), parallel, new[] { Saved(141851, 3m, 90m) }, new[] { 141851 }, Array.Empty<int>(), "MG");

            Assert.Empty(result.Changed);
            Assert.Contains(result.TakenMeanwhile, e => e.Contains("issue 129999", StringComparison.Ordinal));
        }

        [Fact]
        public void Stock_of_untouched_removed_and_added_lines_is_checked()
        {
            // 11/98 rebuilt: line 1 stays, line 2 goes, a new line 3 comes in 10 for 415.00.
            var lines = new[] { Line(1, 9m, 10m, symbol: "A"), Line(2, 15m, 10m, symbol: "B") };
            var (plan, errors) = Rules.MakePlan(new[] { Remove(2), Add("PHH0071", 10m, 41.50m) }, lines, Name);
            Assert.Empty(errors);
            var before = new List<Rules.StockRecord>
            {
                Rec(Rules.StockReceipt, 601, 1, 9m), Rec(Rules.StockCost, 701, 1, 9m, cost: 90m, order: 0),
                Rec(Rules.StockReceipt, 602, 2, 15m), Rec(Rules.StockCost, 702, 2, 15m, cost: 150m, order: 0),
            };
            var after = new List<Rules.StockRecord>
            {
                Rec(Rules.StockReceipt, 601, 1, 9m), Rec(Rules.StockCost, 701, 1, 9m, cost: 90m, order: 0),
                Rec(Rules.StockReceipt, 603, 3, 10m), Rec(Rules.StockCost, 703, 3, 10m, cost: 415m, order: 0),
            };
            var saved = new[] { Saved(1, 9m, 90m), Saved(3, 10m, 415m) };

            Assert.Empty(Rules.CheckStockSaved(plan, before, after, saved, new[] { 1, 2 }, Array.Empty<int>(), "MG").Changed);
            Assert.Contains(Rules.CheckStockSaved(plan, before, after, saved, new[] { 1, 2 }, new[] { 602 }, "MG").Changed,
                e => e.Contains("receipt 602 of removed line 2", StringComparison.Ordinal));

            var untouchedMoved = after.Select(r => r.Id == 601 ? r with { Quantity = 8m } : r).ToList();
            Assert.Contains(Rules.CheckStockSaved(plan, before, untouchedMoved, saved, new[] { 1, 2 }, Array.Empty<int>(), "MG").Changed,
                e => e.StartsWith("stock: (receipt 601", StringComparison.Ordinal));

            var addedWithout = after.Where(r => r.LineId != 3).ToList();
            Assert.Contains(Rules.CheckStockSaved(plan, before, addedWithout, saved, new[] { 1, 2 }, Array.Empty<int>(), "MG").Changed,
                e => e.Contains("line 3", StringComparison.Ordinal) && e.Contains("receipts bring in 0", StringComparison.Ordinal));

            var otherWarehouse = after.Select(r => r.Id == 603 ? r with { Warehouse = "MS" } : r).ToList();
            Assert.Contains(Rules.CheckStockSaved(plan, before, otherWarehouse, saved, new[] { 1, 2 }, Array.Empty<int>(), "MG").Changed,
                e => e.Contains("warehouse MS", StringComparison.Ordinal));
        }

        [Fact]
        public void Stock_read_again_right_before_the_save_refuses_what_no_longer_fits()
        {
            // The plan lowers 4 to 1 with nothing taken; meanwhile a WZ in Subiekt took 2 from the line.
            var lines = new[] { Hammers(0m) };
            var operations = new[] { Change(141851, 1m) };
            var (plan, _) = Rules.MakePlan(operations, lines, Name);
            var first = Hammers0982().Where(r => r.Kind != Rules.StockIssue).ToList();
            var second = first.Append(Rec(Rules.StockIssue, 130001, 141851, 2m, cost: 60m, document: 40)).ToList();

            var (errors, warnings) = Rules.CheckStockAgain(operations, lines, plan, first, second, Name);

            Assert.Contains(errors, e => e.Contains("cannot go down to 1", StringComparison.Ordinal));
            Assert.Contains(warnings, e => e.Contains("issue 130001", StringComparison.Ordinal));

            var still = first.Append(Rec(Rules.StockIssue, 130001, 141851, 1m, cost: 30m, document: 40)).ToList();
            var (none, noted) = Rules.CheckStockAgain(operations, lines, plan, first, still, Name);
            Assert.Empty(none);
            Assert.Single(noted);
        }

        [Fact]
        public void An_issue_of_another_branch_loses_its_document_and_cost()
        {
            var hidden = Rec(Rules.StockIssue, 129474, 141851, 3m, cost: 90m, document: 22, visible: false);

            var shown = Rules.RedactStock(hidden);

            Assert.True(shown.Withheld);
            Assert.Null(shown.DocumentId);
            Assert.Null(shown.DocumentNumber);
            Assert.Null(shown.Cost);
            Assert.Equal(3m, shown.Quantity);
            var lot = Rec(Rules.StockLot, Lot, 141851, 4m, visible: false);
            Assert.Equal(lot, Rules.RedactStock(lot));
            Assert.Equal(90m, Rules.RedactStock(hidden with { IssuerVisible = true }).Cost);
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
