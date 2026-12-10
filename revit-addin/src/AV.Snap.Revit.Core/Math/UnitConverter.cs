using System;
using System.Globalization;
using AV.Snap.Revit.Core.Models;

namespace AV.Snap.Revit.Core.Math
{
    public static class UnitConverter
    {
        public const double MetresPerFoot = 0.3048;
        public const double FeetPerMetre = 1.0 / 0.3048;
        public const double MillimetresPerFoot = 304.8;

        public static double FeetToMetres(double feet) => feet * MetresPerFoot;
        public static double MetresToFeet(double metres) => metres * FeetPerMetre;
        public static double FeetToMillimetres(double feet) => feet * MillimetresPerFoot;
        public static double MillimetresToFeet(double mm) => mm / MillimetresPerFoot;

        public static double FromDisplayUnitsToFeet(double value, DisplayUnitSystem unit)
        {
            switch (unit)
            {
                case DisplayUnitSystem.Metres:
                    return MetresToFeet(value);
                case DisplayUnitSystem.Millimetres:
                    return MillimetresToFeet(value);
                case DisplayUnitSystem.Feet:
                case DisplayUnitSystem.AutoFromRevit:
                default:
                    return value;
            }
        }

        public static double FromFeetToDisplayUnits(double feet, DisplayUnitSystem unit)
        {
            switch (unit)
            {
                case DisplayUnitSystem.Metres:
                    return FeetToMetres(feet);
                case DisplayUnitSystem.Millimetres:
                    return FeetToMillimetres(feet);
                case DisplayUnitSystem.Feet:
                case DisplayUnitSystem.AutoFromRevit:
                default:
                    return feet;
            }
        }

        public static string UnitSuffix(DisplayUnitSystem unit)
        {
            switch (unit)
            {
                case DisplayUnitSystem.Metres:
                    return "m";
                case DisplayUnitSystem.Millimetres:
                    return "mm";
                default:
                    return "ft";
            }
        }

        public static string FormatLength(double feet, DisplayUnitSystem unit, int decimals = 3)
        {
            double val = FromFeetToDisplayUnits(feet, unit);
            string fmt = "F" + System.Math.Max(0, decimals).ToString(CultureInfo.InvariantCulture);
            return string.Format(CultureInfo.InvariantCulture, "{0} {1}", val.ToString(fmt, CultureInfo.InvariantCulture), UnitSuffix(unit));
        }

        public static string FormatDualLength(double feet)
        {
            double metres = FeetToMetres(feet);
            return string.Format(CultureInfo.InvariantCulture, "{0:F3} ft ({1:F3} m)", feet, metres);
        }
    }
}
