// Copyright 2011 the V8 project authors. All rights reserved.
// BSD-3-Clause adaptation; see licenses/V8DateParser/.
namespace WhaleDeck.Infrastructure;

internal static partial class TavernDateParser
{
    private static Token ParseIso(ref Scanner scanner, Day day, Time time, Offset offset)
    {
        if (scanner.Peek.Sign)
        {
            var sign = scanner.Next();
            if (!scanner.Peek.Number(6)) return sign;
            var year = scanner.Next().Value;
            if (sign.Is('-') && year == 0) return sign;
            day.Add(sign.Is('-') ? -year : year);
        }
        else if (scanner.Peek.Number(4)) day.Add(scanner.Next().Value);
        else return scanner.Next();
        if (scanner.Skip('-'))
        {
            if (!scanner.Peek.Number(2) || scanner.Peek.Value is < 1 or > 12) return scanner.Next();
            day.Add(scanner.Next().Value);
            if (scanner.Skip('-'))
            {
                if (!scanner.Peek.Number(2) || scanner.Peek.Value is < 1 or > 31) return scanner.Next();
                day.Add(scanner.Next().Value);
            }
        }
        if (scanner.Peek.Kind != Kind.Word || scanner.Peek.Word != Word.Separator)
        {
            if (scanner.Peek.Kind != Kind.End) return scanner.Next();
        }
        else
        {
            scanner.Next();
            if (!scanner.Peek.Number(2) || scanner.Peek.Value is < 0 or > 24) return new(Kind.Invalid);
            var midnight = scanner.Peek.Value == 24;
            time.Add(scanner.Next().Value);
            if (!scanner.Skip(':') || !scanner.Peek.Number(2) || scanner.Peek.Value is < 0 or > 59 ||
                midnight && scanner.Peek.Value != 0) return new(Kind.Invalid);
            time.Add(scanner.Next().Value);
            if (scanner.Skip(':'))
            {
                if (!scanner.Peek.Number(2) || scanner.Peek.Value is < 0 or > 59 || midnight && scanner.Peek.Value != 0) return new(Kind.Invalid);
                time.Add(scanner.Next().Value);
                if (scanner.Skip('.'))
                {
                    if (scanner.Peek.Kind != Kind.Number || midnight && scanner.Peek.Value != 0) return new(Kind.Invalid);
                    time.Add(Milliseconds(scanner.Next()));
                }
            }
            if (scanner.Peek.Z) { scanner.Next(); offset.Set(0); }
            else if (scanner.Peek.Sign)
            {
                offset.Sign = scanner.Next().Is('+') ? 1 : -1;
                if (scanner.Peek.Number(4))
                {
                    var value = scanner.Next().Value; var hour = value / 100; var minute = value % 100;
                    if (hour is < 0 or > 23 || minute is < 0 or > 59) return new(Kind.Invalid);
                    offset.Hour = hour; offset.Minute = minute;
                }
                else
                {
                    if (!scanner.Peek.Number(2) || scanner.Peek.Value is < 0 or > 23) return new(Kind.Invalid);
                    offset.Hour = scanner.Next().Value;
                    if (!scanner.Skip(':') || !scanner.Peek.Number(2) || scanner.Peek.Value is < 0 or > 59) return new(Kind.Invalid);
                    offset.Minute = scanner.Next().Value;
                }
            }
            if (scanner.Peek.Kind != Kind.End) return new(Kind.Invalid);
        }
        if (offset.Hour == None && time.Count == 0) offset.Set(0);
        day.Iso = true;
        return new(Kind.End);
    }
}
