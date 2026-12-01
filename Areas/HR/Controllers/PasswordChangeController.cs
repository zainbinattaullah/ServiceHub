using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;
using ServiceHub.Areas.HR.Models;
using ServiceHub.Controllers;
using ServiceHub.Data;
using System.Globalization;

namespace ServiceHub.Areas.HR.Controllers
{
    [Area("HR")]
    [Authorize]
    public class PasswordChangeController : Controller
    {
        private readonly IConfiguration _configuration;
        private readonly ServiceHubContext _context;
        private readonly TimeWindowService _timeWindowService;
        private readonly ILogger<PasswordChangeController> _logger;

        public PasswordChangeController(IConfiguration configuration, ServiceHubContext context, TimeWindowService timeWindowService,
                                        ILogger<PasswordChangeController> logger)
        {
            _configuration = configuration;
            _context = context;
            _timeWindowService = timeWindowService;
            _logger = logger;
        }

        public IActionResult Index()
        {
            ViewBag.TransferWindowMessage = _timeWindowService.GetTransferWindowMessage();
            ViewBag.IsTransferWindowOpen = _timeWindowService.IsTransferWindowOpen();
            ViewBag.NextWindowChange = _timeWindowService.GetNextWindowChange()?.TotalMilliseconds;
            return View();
        }       

        /// <summary>
        /// Returns the port for a machine. Prefer <paramref name="id"/>: several terminals can
        /// share one IP on different ports, so an IP lookup is only answered when unique.
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetMachinePort(int? id, string? ip)
        {
            if (id is > 0)
            {
                var port = await _context.AttendenceMachines.Where(m => m.Id == id).Select(m => (int?)m.Port).FirstOrDefaultAsync();
                _logger.LogInformation("GetMachinePort(id={Id}) -> {Port}", id, port);
                return port.HasValue ? Json(port.Value) : NotFound();
            }

            var ports = await _context.AttendenceMachines.Where(m => m.IpAddress == ip).Select(m => m.Port).ToListAsync();
            if (ports.Count > 1)
            {
                _logger.LogWarning("GetMachinePort(ip={IP}) is ambiguous — {Count} machines share it (ports {Ports}).", ip, ports.Count, string.Join(",", ports));
                return BadRequest($"IP {ip} is shared by {ports.Count} machines; select the machine instead.");
            }
            _logger.LogInformation("GetMachinePort(ip={IP}) -> {Port}", ip, ports.FirstOrDefault());
            return Json(ports.FirstOrDefault());
        }

        [HttpPost]
        public async Task<IActionResult> ChangePassword([FromBody] PasswordChangeRequest request)
        {
            if (!_timeWindowService.IsTransferWindowOpen())
            {
                _logger.LogWarning("Password change for user {UserID} rejected — outside transfer window.", request?.UserID);
                return StatusCode(403, new { success = false, message = _timeWindowService.GetTransferWindowMessage() });
            }
            if (request == null)
                return BadRequest(new { success = false, message = "Invalid request." });

            // Take IP and port from the machine record the user picked, not from the browser.
            if (request.MachineId is > 0)
            {
                var machine = await _context.AttendenceMachines.AsNoTracking().FirstOrDefaultAsync(m => m.Id == request.MachineId);
                if (machine == null)
                {
                    _logger.LogWarning("Password change rejected — machine #{Id} not found.", request.MachineId);
                    return BadRequest(new { success = false, message = $"Machine #{request.MachineId} not found." });
                }
                request.IP = machine.IpAddress;
                request.Port = machine.Port;
            }

            _logger.LogInformation("Password change requested by {User} for device user {UserID} on #{Id} {IP}:{Port}",
                User.Identity?.Name, request.UserID, request.MachineId, request.IP, request.Port);

            using (var client = new HttpClient())
            {
                var response = await client.PostAsJsonAsync("http://localhost:5000/api/updatepassword/", request);
                var content = await response.Content.ReadAsStringAsync();
                _logger.LogInformation("Password change for {UserID} on {IP}:{Port}: HTTP {Status} {Body}",
                    request.UserID, request.IP, request.Port, (int)response.StatusCode, content);
                // Return response if not even HTTP success
                if (!response.IsSuccessStatusCode)
                {
                    return Content(content, "application/json");
                }
                // Parse response content to extract success flag
                try
                {
                    var result = Newtonsoft.Json.Linq.JObject.Parse(content);
                    bool isSuccess = result["success"]?.Value<bool>() ?? false;

                    if (isSuccess)
                    {
                        var log = new PasswordChangeLog
                        {
                            IP = request.IP,
                            UserID = request.UserID,
                            OldPassword = PasswordEncryptionHelper.Encrypt(request.OldPassword),
                            NewPassword = PasswordEncryptionHelper.Encrypt(request.NewPassword),
                            ChangedAt = DateTime.Now
                        };
                        _context.PasswordChangeLog.Add(log);
                        await _context.SaveChangesAsync();
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Password change for {UserID} on {IP}:{Port}: could not parse/save response.", request.UserID, request.IP, request.Port);
                    return StatusCode(500, new { success = false, message = "Failed to parse response from password API. " + ex.Message });
                }

                return Content(content, "application/json");
            }
        }
    }
}
