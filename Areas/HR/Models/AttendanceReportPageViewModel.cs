namespace ServiceHub.Areas.HR.Models
{
    public class AttendanceReportPageViewModel
    {
        public List<IdNameItem> Departments { get; set; } = new();
        public List<LocationDropdown> Locations { get; set; } = new();
        public List<IdNameItem> Areas { get; set; } = new();
        public List<IdNameItem> Regions { get; set; } = new();
    }

    /// <summary>Id/Name pair used to populate the filter dropdowns.</summary>
    public class IdNameItem
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    public class LocationDropdown
    {
        public int Id { get; set; }
        public string Name { get; set; }
    }
}