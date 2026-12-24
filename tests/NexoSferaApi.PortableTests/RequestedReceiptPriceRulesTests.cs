using NexoSferaApi.Helpers;
using Xunit;
using Rules = NexoSferaApi.Helpers.RequestedReceiptPriceRules;

namespace NexoSferaApi.PortableTests
{
    /// <summary><c>priceNet</c> on a new PZ or PW: a line asked for at 207.00 was saved at 184.00 (discount 11.11 %).</summary>
    public sealed class RequestedReceiptPriceRulesTests
    {
        /// <summary>
        /// <c>Cena</c> of a line as Nexo calculates it (<c>OperacjePrzeliczaniaPozycjiNetto.PrzeliczOdDanychWejsciowych</c>):
        /// every write recalculates, but a discount only when it is the member the kind of discount names.
        /// </summary>
        public sealed class NexoPrice
        {
            private readonly bool _byAmount;
            private decimal _before;
            private decimal _percent;
            private decimal _amount;

            public NexoPrice(decimal before, decimal percent = 0m, decimal amount = 0m)
            {
                _byAmount = amount != 0m;
                (_before, _percent, _amount) = (before, percent, amount);
                Recalculate();
            }

            public int DiscountWrites { get; private set; }

            public decimal NettoPoRabacie { get; private set; }

            public decimal NettoPrzedRabatem
            {
                get => _before;
                set { _before = Math.Round(value, 2, MidpointRounding.AwayFromZero); Recalculate(); }
            }

            public decimal RabatProcent
            {
                get => _percent;
                set { DiscountWrites++; _percent = value; if (!_byAmount) Recalculate(); }
            }

            public decimal RabatWartosc
            {
                get => _amount;
                set { DiscountWrites++; _amount = value; if (_byAmount) Recalculate(); }
            }

            private void Recalculate()
            {
                if (_byAmount)
                {
                    NettoPoRabacie = _before - _amount;
                    _percent = _before == 0m ? 0m : Math.Round(_amount / _before, 4);
                }
                else
                {
                    NettoPoRabacie = Math.Round((1m - _percent) * _before, 2, MidpointRounding.AwayFromZero);
                    _amount = _before - NettoPoRabacie;
                }
            }
        }

        private static Rules.Line Read(decimal asked, NexoPrice price) =>
            new(0, "TOWAR001", asked, price.NettoPoRabacie, price.RabatProcent, price.RabatWartosc);

        [Theory]
        [InlineData(0.1111, 0)]
        [InlineData(0.6826, 0)]
        [InlineData(0, 23)]
        public void An_automatic_discount_does_not_lower_the_price_asked_for(double percent, double amount)
        {
            var price = new NexoPrice(250m, (decimal)percent, (decimal)amount);

            Rules.RemoveDiscount(price);
            price.NettoPrzedRabatem = 207m;

            Assert.Equal(207m, price.NettoPoRabacie);
            Assert.Empty(Rules.Refusals(new[] { Read(207m, price) }));
        }

        [Fact]
        public void A_line_without_a_discount_is_left_alone()
        {
            var price = new NexoPrice(250m);

            Rules.RemoveDiscount(price);

            Assert.Equal(0, price.DiscountWrites);
        }

        [Fact]
        public void A_discount_that_stays_refuses_with_the_line_both_prices_and_the_discount()
        {
            var price = new NexoPrice(250m, 0.1111m) { NettoPrzedRabatem = 207m };

            var refusal = Assert.Single(Rules.Refusals(new[] { Read(207m, price) with { Index = 3 } }));

            Assert.Equal("items[3] (TOWAR001): priceNet 207.00 was asked for, Nexo computes 184.00 (discount 11.11 %, amount 23.00); "
                + "nothing was saved.", refusal);
        }

        [Fact]
        public void Only_the_lines_that_differ_are_refused()
        {
            var refusals = Rules.Refusals(new Rules.Line[]
            {
                new(0, "A", 10m, 10m, 0m, 0m),
                new(1, "B", 10m, 9.99m, 0m, 0m),
                new(2, "C", 10m, null, 0m, 0m),
                new(3, "D", 10m, 10m, 0.05m, 0m),
            });

            Assert.Equal(3, refusals.Count);
            Assert.StartsWith("items[1] (B)", refusals[0]);
            Assert.Contains("cannot be read", refusals[1]);
            Assert.Contains("discount 5.00 %", refusals[2]);
        }

        [Theory]
        [InlineData("207", "207.00", true)]
        [InlineData("207.00", "207.01", false)]
        [InlineData("207.00", "206.9999", false)]
        [InlineData("207.00", "207.004", false)]
        [InlineData("12.3456", "12.35", true)]
        [InlineData("12.3456", "12.346", true)]
        [InlineData("12.3456", "12.3456", true)]
        [InlineData("12.3456", "12.34", false)]
        [InlineData("12.345", "12.35", true)]
        [InlineData("12.345", "12.34", true)]
        [InlineData("207.50", "208", false)]
        [InlineData("0", "0", true)]
        [InlineData("0", "0.01", false)]
        [InlineData("0.004", "0.00", false)]
        public void Only_rounding_to_two_or_more_decimals_is_accepted(string asked, string price, bool holds)
        {
            var culture = System.Globalization.CultureInfo.InvariantCulture;

            Assert.Equal(holds, Rules.Holds(decimal.Parse(asked, culture), decimal.Parse(price, culture)));
        }

        [Fact]
        public void A_rounded_price_is_named()
        {
            var notes = Rules.RoundingNotes(new Rules.Line[] { new(0, "A", 10m, 10m, 0m, 0m), new(1, "B", 12.3456m, 12.35m, 0m, 0m) });

            Assert.Equal("items[1] (B): Nexo rounded priceNet 12.3456 to 12.35", Assert.Single(notes));
        }
    }
}
