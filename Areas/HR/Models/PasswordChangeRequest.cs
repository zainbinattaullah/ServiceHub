namespace ServiceHub.Areas.HR.Models
{
    public class PasswordChangeRequest
    {
        /// <summary>Preferred: the machine picked in the UI. IP/Port are filled from it server-side.</summary>
        public int? MachineId { get; set; }
        public string IP { get; set; }
        public int Port { get; set; }
        public string UserID { get; set; }
        public string OldPassword { get; set; }
        public string NewPassword { get; set; }
    }
}
