// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Globalization;
using Xunit;

namespace Shoddy.Tests.Conformance;

/// <summary>
/// F02 story S7, a character is a code point: the engine test. A case file
/// runs under one locale; this runs the same words under several, which is
/// what S7.5 asks. The cases in conformance/s07/ prove the rest.
/// </summary>
[Collection("golden")]
public class S07Tests
{
    [Theory]
    [InlineData("tr-TR")]
    [InlineData("az-Latn-AZ")]
    [InlineData("lt-LT")]
    [InlineData("en-US")]
    [InlineData("")]
    public void S7_5_UpperAndLowerAreTheSameUnderEveryLocale(string locale)
    {
        CultureInfo culture = CultureInfo.CurrentCulture, ui = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo(locale);
            Assert.Equal("Array(73)\nArray(105)\nArray(201, 931)\nArray(233, 963)\n",
                BytesPrograms.Runs(
                    "Print(Codes(Upper(\"i\")))",
                    "Print(Codes(Lower(\"I\")))",
                    "Print(Codes(Upper(Chr(233) & Chr(963))))",
                    "Print(Codes(Lower(Chr(201) & Chr(931))))"));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = ui;
        }
    }
}
