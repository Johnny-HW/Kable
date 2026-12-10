namespace Kable.Gem300.E39;

using System;
using Kable.Hsms.Secs2;

/// <summary>
/// Evaluates SEMI E39 S14F1 attribute filter predicates against <see cref="E39ObjectRecord"/> values.
/// </summary>
internal static class E39FilterEvaluator
{
    public static bool Matches(E39ObjectRecord record, E39AttributeFilter filter)
    {
        bool exists = record.TryGetAttribute(filter.AttributeName, out SecsItem? actual) && actual is not null;
        if (filter.Relation == E39FilterRelation.Present)
        {
            return exists;
        }

        if (!exists)
        {
            return false;
        }

        if (!TryCompare(actual!, filter.Value, out int comparison))
        {
            return filter.Relation == E39FilterRelation.NotEqual && !AreEqual(actual!, filter.Value);
        }

        return filter.Relation switch
        {
            E39FilterRelation.Equal => comparison == 0,
            E39FilterRelation.NotEqual => comparison != 0,
            E39FilterRelation.LessThan => comparison < 0,
            E39FilterRelation.LessThanOrEqual => comparison <= 0,
            E39FilterRelation.GreaterThan => comparison > 0,
            E39FilterRelation.GreaterThanOrEqual => comparison >= 0,
            _ => false
        };
    }

    private static bool TryCompare(SecsItem left, SecsItem right, out int comparison)
    {
        if (left.Format is SecsItemFormat.Ascii or SecsItemFormat.Jis8 &&
            right.Format is SecsItemFormat.Ascii or SecsItemFormat.Jis8)
        {
            comparison = string.CompareOrdinal(left.GetString(), right.GetString());
            return true;
        }

        if (TryAsDouble(left, out double lNum) && TryAsDouble(right, out double rNum))
        {
            comparison = lNum.CompareTo(rNum);
            return true;
        }

        comparison = 0;
        return false;
    }

    private static bool AreEqual(SecsItem left, SecsItem right)
    {
        if (left.Format != right.Format || left.Count != right.Count)
        {
            return false;
        }

        if (left.Format is SecsItemFormat.Binary or SecsItemFormat.U1)
        {
            return left.GetBytes().SequenceEqual(right.GetBytes());
        }

        if (left.Format == SecsItemFormat.List)
        {
            for (int i = 0; i < left.Count; i++)
            {
                if (!AreEqual(left[i], right[i]))
                {
                    return false;
                }
            }

            return true;
        }

        return TryCompare(left, right, out int cmp) && cmp == 0;
    }

    private static bool TryAsDouble(SecsItem item, out double value)
    {
        if (item.Count != 1)
        {
            value = 0;
            return false;
        }

        switch (item.Format)
        {
            case SecsItemFormat.Boolean:
                value = item.GetBoolean() ? 1 : 0;
                return true;
            case SecsItemFormat.I1:
                value = item.GetI1();
                return true;
            case SecsItemFormat.I2:
                value = item.GetI2();
                return true;
            case SecsItemFormat.I4:
                value = item.GetI4();
                return true;
            case SecsItemFormat.I8:
                value = item.GetI8();
                return true;
            case SecsItemFormat.U1:
                value = item.GetU1();
                return true;
            case SecsItemFormat.U2:
                value = item.GetU2();
                return true;
            case SecsItemFormat.U4:
                value = item.GetU4();
                return true;
            case SecsItemFormat.U8:
                value = item.GetU8();
                return true;
            case SecsItemFormat.F4:
                value = item.GetF4();
                return true;
            case SecsItemFormat.F8:
                value = item.GetF8();
                return true;
            default:
                value = 0;
                return false;
        }
    }
}
