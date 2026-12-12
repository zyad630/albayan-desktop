using System;

namespace CenterManagmentSystem.Generic;

public static class RamadanHelper
{
    /// <summary>
    /// Checks if the current date is within the Ramadan 2026 season.
    /// Ramadan 2026 is projected to be from Feb 18 to Mar 19.
    /// </summary>
    public static bool IsRamadanSeason
    {
        get
        {
            var today = DateTime.Now.Date;
            var start = new DateTime(2026, 2, 18);
            var end = new DateTime(2026, 3, 22); // Adding a few days for Eid margin
            
            return today >= start && today <= end;
        }
    }

    // For testing/preview you could force this to true
    // public static bool IsRamadanSeason => true;
}
