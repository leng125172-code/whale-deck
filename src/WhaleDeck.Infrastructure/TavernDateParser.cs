// Copyright 2011 the V8 project authors. All rights reserved.
// C# adaptation of Node v26.13.0 deps/v8/src/date/dateparser{,-inl}.{h,cc}.
// BSD-3-Clause terms and source attribution: licenses/V8DateParser/.
using System.Diagnostics;
using System.Text;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure;

internal static partial class TavernDateParser
{
    private const int None = int.MaxValue;
    private enum Kind { Invalid, End, Unknown, White, Number, Symbol, Word }
    private enum Word { Invalid, Month, Zone, Separator, Meridiem }
    private readonly record struct Token(Kind Kind, int Value = 0, int Length = 0, Word Word = Word.Invalid)
    {
        public bool Is(char value) => Kind == Kind.Symbol && Value == value;
        public bool Number(int length) => Kind == Kind.Number && Length == length;
        public bool Sign => Is('+') || Is('-');
        public bool Z => Kind == Kind.Word && Word == Word.Zone && Value == 0 && Length == 1;
    }

    public static bool TryParse(string input, TimeZoneInfo zone, CancellationToken token, out long milliseconds)
    {
        token.ThrowIfCancellationRequested();
        if (input.Length > TavernContext.MaximumBytes || Encoding.UTF8.GetByteCount(input) > TavernContext.MaximumBytes)
            throw new ArgumentException("TAVERN_TIME_LIMIT");
        milliseconds = long.MinValue;
        var scanner = new Scanner(input, token);
        var day = new Day(); var time = new Time(); var offset = new Offset();
        var next = ParseIso(ref scanner, day, time, offset);
        if (next.Kind == Kind.Invalid) return false;
        var readNumber = day.Count != 0;
        for (var item = next; item.Kind != Kind.End; item = scanner.Next())
        {
            scanner.Check();
            if (item.Kind == Kind.Number)
            {
                readNumber = true;
                var number = item.Value;
                if (scanner.Skip(':'))
                {
                    if (scanner.Skip(':'))
                    {
                        if (time.Count != 0) return false;
                        time.Add(number); time.Add(0);
                    }
                    else
                    {
                        if (!time.Add(number)) return false;
                        if (scanner.Peek.Is('.')) scanner.Next();
                    }
                }
                else if (scanner.Skip('.') && time.Expects(number))
                {
                    time.Add(number);
                    if (scanner.Peek.Kind != Kind.Number) return false;
                    time.AddFinal(Milliseconds(scanner.Next()));
                }
                else if (offset.Expects(number)) offset.Minute = number;
                else if (time.Expects(number))
                {
                    time.AddFinal(number);
                    var peek = scanner.Peek;
                    if (peek.Kind is not (Kind.End or Kind.White) && !peek.Z && !peek.Sign) return false;
                }
                else
                {
                    if (!day.Add(number)) return false;
                    scanner.Skip('-');
                }
            }
            else if (item.Kind == Kind.Word)
            {
                if (item.Word == Word.Meridiem && time.Count != 0) time.HourOffset = item.Value;
                else if (item.Word == Word.Month) { day.Month = item.Value; scanner.Skip('-'); }
                else if (item.Word == Word.Zone && readNumber) offset.Set(item.Value);
                else if (readNumber || scanner.Peek.Kind == Kind.Number) return false;
            }
            else if (item.Sign && (offset.IsUtc || time.Count != 0))
            {
                offset.Sign = item.Value == '+' ? 1 : -1;
                var number = 0; var length = 0;
                if (scanner.Peek.Kind == Kind.Number)
                { var value = scanner.Next(); number = value.Value; length = value.Length; }
                readNumber = true;
                if (scanner.Peek.Is(':')) { offset.Hour = number; offset.Minute = None; }
                else if (length is 1 or 2) { offset.Hour = number; offset.Minute = 0; }
                else if (length is 3 or 4) { offset.Hour = number / 100; offset.Minute = number % 100; }
                else return false;
            }
            else if ((item.Sign || item.Is(')')) && readNumber) return false;
        }
        if (!day.Write(out var year, out var month, out var date) || !time.Write(out var timeMilliseconds) ||
            !offset.Write(out var offsetSeconds)) return false;
        var wall = Days(year, month, date) * 86400000d + timeMilliseconds;
        var utc = offsetSeconds.HasValue ? wall - offsetSeconds.Value * 1000d : TavernDateZone.ToUtc(wall, zone.Id);
        if (!double.IsFinite(utc) || Math.Abs(utc) > 8640000000000000d) return false;
        milliseconds = (long)Math.Truncate(utc);
        return true;
    }

    private static long Days(int year, int month, int day)
    {
        // Proleptic Gregorian arithmetic, including year zero and negative years.
        long adjusted = (long)year - (month <= 2 ? 1 : 0);
        var era = (adjusted >= 0 ? adjusted : adjusted - 399) / 400;
        var y = adjusted - era * 400;
        var m = month + (month > 2 ? -3 : 9);
        var days = (153 * m + 2) / 5 + day - 1;
        return era * 146097 + y * 365 + y / 4 - y / 100 + days - 719468;
    }

    private static int Milliseconds(Token value)
    {
        var number = value.Value; var length = value.Length;
        if (length < 3) return number * (length == 1 ? 100 : 10);
        for (var digits = Math.Min(length, 9); digits > 3; digits--) number /= 10;
        return number;
    }

    private sealed class Day
    {
        private readonly int[] values = new int[3];
        public int Count { get; private set; }
        public int Month { get; set; } = None;
        public bool Iso { get; set; }
        public bool Add(int value) { if (Count == 3) return false; values[Count++] = value; return true; }
        public bool Write(out int year, out int month, out int day)
        {
            year = 0; month = day = None;
            if (Count == 0) return false;
            while (Count < 3) values[Count++] = 1;
            if (Month == None)
            {
                if (Iso || values[0] is < 1 or > 31) { year = values[0]; month = values[1]; day = values[2]; }
                else { month = values[0]; day = values[1]; year = values[2]; }
            }
            else
            {
                month = Month;
                if (values[0] is < 1 or > 31) { year = values[0]; day = values[1]; }
                else { day = values[0]; year = values[1]; }
            }
            if (!Iso)
            {
                if (year is >= 0 and <= 49) year += 2000;
                else if (year is >= 50 and <= 99) year += 1900;
            }
            return month is >= 1 and <= 12 && day is >= 1 and <= 31;
        }
    }

    private sealed class Time
    {
        private readonly int[] values = new int[4];
        public int Count { get; private set; }
        public int HourOffset { get; set; } = None;
        public bool Expects(int value) => Count is 1 or 2 && value is >= 0 and <= 59 || Count == 3 && value is >= 0 and <= 999;
        public bool Add(int value) { if (Count == 4) return false; values[Count++] = value; return true; }
        public bool AddFinal(int value) { if (!Add(value)) return false; while (Count < 4) values[Count++] = 0; return true; }
        public bool Write(out long milliseconds)
        {
            milliseconds = 0;
            var hour = values[0]; var minute = values[1]; var second = values[2]; var ms = values[3];
            if (HourOffset != None)
            { if (hour is < 0 or > 12) return false; hour = hour % 12 + HourOffset; }
            if (!(hour is >= 0 and <= 23 && minute is >= 0 and <= 59 && second is >= 0 and <= 59 && ms is >= 0 and <= 999) &&
                !(hour == 24 && minute == 0 && second == 0 && ms == 0)) return false;
            milliseconds = ((hour * 60L + minute) * 60 + second) * 1000 + ms;
            return true;
        }
    }

    private sealed class Offset
    {
        public int Sign { get; set; } = None;
        public int Hour { get; set; } = None;
        public int Minute { get; set; } = None;
        public bool IsUtc => Hour == 0 && Minute == 0;
        public bool Expects(int value) => Hour != None && Minute == None && value is >= 0 and <= 59;
        public void Set(int hours) { Sign = hours < 0 ? -1 : 1; Hour = hours * Sign; Minute = 0; }
        public bool Write(out int? seconds)
        {
            seconds = null;
            if (Sign == None) return true;
            var total = unchecked((uint)(Hour == None ? 0 : Hour) * 3600u + (uint)(Minute == None ? 0 : Minute) * 60u);
            if (total > int.MaxValue) return false;
            seconds = Sign < 0 ? -(int)total : (int)total;
            return true;
        }
    }

    private ref struct Scanner
    {
        private readonly ReadOnlySpan<char> input;
        private readonly CancellationToken token;
        private readonly long started;
        private int position;
        public Token Peek { get; private set; }
        public Scanner(string input, CancellationToken token)
        { this.input = input; this.token = token; started = Stopwatch.GetTimestamp(); position = 0; Peek = default; Peek = Scan(); }
        public void Check()
        {
            token.ThrowIfCancellationRequested();
            if (Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(2)) throw new ArgumentException("TAVERN_TIME_LIMIT");
        }
        private char Current => position >= input.Length ? '\0' : input[position];
        private void Advance() { position++; if ((position & 1023) == 0) Check(); }
        public Token Next() { var result = Peek; Peek = Scan(); return result; }
        public bool Skip(char value) { if (!Peek.Is(value)) return false; Peek = Scan(); return true; }
        private Token Scan()
        {
            var start = position; var character = Current;
            if (character == '\0') return new(Kind.End);
            if (char.IsAsciiDigit(character))
            {
                var value = 0; var digits = 0;
                while (Current == '0') Advance();
                while (char.IsAsciiDigit(Current))
                { if (digits < 9) value = value * 10 + Current - '0'; digits++; Advance(); }
                return new(Kind.Number, value, position - start);
            }
            if (character is ':' or '-' or '+' or '.' or ')') { Advance(); return new(Kind.Symbol, character, 1); }
            if (character >= 'A' && !White(character))
            {
                Span<char> prefix = stackalloc char[3]; prefix.Clear();
                while (Current >= 'A' && !White(Current))
                {
                    if (position - start < 3) prefix[position - start] = Current is >= 'A' and <= 'Z' ? (char)(Current + 32) : Current;
                    Advance();
                }
                var length = position - start;
                var word = Keyword(prefix, length);
                return new(Kind.Word, word.Value, length, word.Word);
            }
            if (White(character) || character is '\r' or '\n' or '\u2028' or '\u2029')
            { Advance(); return new(Kind.White, Length: 1); }
            if (character == '(')
            {
                var balance = 0;
                do { if (Current == ')') balance--; else if (Current == '(') balance++; Advance(); }
                while (balance > 0 && Current != '\0');
                return new(Kind.Unknown);
            }
            Advance(); return new(Kind.Unknown);
        }
        private static bool White(char value) => value is '\t' or '\v' or '\f' or ' ' or '\u00a0' or '\u1680' or
            >= '\u2000' and <= '\u200a' or '\u202f' or '\u205f' or '\u3000' or '\ufeff';
    }

    private static (Word Word, int Value) Keyword(ReadOnlySpan<char> prefix, int length)
    {
        var month = prefix switch
        {
            "jan" => 1, "feb" => 2, "mar" => 3, "apr" => 4, "may" => 5, "jun" => 6,
            "jul" => 7, "aug" => 8, "sep" => 9, "oct" => 10, "nov" => 11, "dec" => 12, _ => 0
        };
        if (month != 0) return (Word.Month, month);
        if (length > 3) return (Word.Invalid, 0);
        return prefix switch
        {
            "am\0" => (Word.Meridiem, 0), "pm\0" => (Word.Meridiem, 12), "t\0\0" => (Word.Separator, 0),
            "ut\0" or "utc" or "gmt" or "z\0\0" => (Word.Zone, 0),
            "cdt" or "est" => (Word.Zone, -5), "cst" or "mdt" => (Word.Zone, -6),
            "edt" => (Word.Zone, -4), "mst" or "pdt" => (Word.Zone, -7), "pst" => (Word.Zone, -8),
            _ => (Word.Invalid, 0)
        };
    }
}
