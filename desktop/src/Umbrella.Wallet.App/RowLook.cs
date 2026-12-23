namespace Umbrella.Wallet.App;

/// <summary>
/// What a row's words and colours were worked out for: the language, the currency and its rate, the theme.
///
/// The rows of the asset and market lists hold numbers and work out their labels when they are drawn. Two
/// rows with the same numbers are therefore not the same row on screen once one of these has changed. Kept
/// in the row, it is part of the comparison, so a list that skips rows that did not change (see
/// <see cref="ListSync"/>) still redraws every one after a change of language, currency or theme.
/// </summary>
public readonly record struct RowLook(string Language, string Currency, decimal Rate, string Theme)
{
    public static RowLook Now => new(Loc.Instance.CurrentCode, Fx.Code, Fx.Rate, Theming.Current);
}
