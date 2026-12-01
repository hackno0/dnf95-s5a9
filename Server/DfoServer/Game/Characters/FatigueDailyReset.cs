namespace DfoServer.Game.Characters;

internal static class FatigueDailyReset
{
    public static int Day(DateTimeOffset now, TimeZoneInfo zone) =>
        DfoServer.GameWorld.Time.ServiceDay.Number(now, zone);

    public static DateTimeOffset NextReset(DateTimeOffset now, TimeZoneInfo zone) =>
        DfoServer.GameWorld.Time.ServiceDay.NextReset(now, zone);

    public static CharacterFatigueState Restore(CharacterFatigueState state, int day, bool blackDiamond,
        ushort ordinaryMax = CharacterFatigueState.OrdinaryMaximum,
        ushort blackDiamondMax = CharacterFatigueState.BlackDiamondMaximum)
    {
        state.Validate();
        if (day <= 0 || day > DateOnly.MaxValue.DayNumber) throw new ArgumentOutOfRangeException(nameof(day));
        if (day <= state.ResetDay) return state;
        ushort targetMax = blackDiamond ? blackDiamondMax : ordinaryMax;
        return state with { Used = 0, Maximum = targetMax, Remaining = targetMax, ResetDay = day };
    }
}
