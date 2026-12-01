using DocumentFormat.OpenXml.InkML;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ServiceHub.Controllers;
using ServiceHub.Data;
using ServiceHub.Models;

namespace ServiceHub.Areas.HR.Controllers
{

    [Area("HR")]
    [Authorize]
    public class TransferEmployee_APIController : Controller
    {
        private readonly ServiceHubContext _dbcontext;
        private readonly TimeWindowService _timeWindowService;
        private readonly ILogger<TransferEmployee_APIController> _logger;

        public TransferEmployee_APIController(ServiceHubContext dbcontext,TimeWindowService timeWindowService,ILogger<TransferEmployee_APIController> logger)
        {
            _dbcontext = dbcontext;
            _timeWindowService = timeWindowService;
            _logger = logger;
        }
        public IActionResult Index()
        {
            ViewBag.IsTransferWindowOpen = _timeWindowService.IsTransferWindowOpen();
            ViewBag.TransferWindowMessage = _timeWindowService.GetTransferWindowMessage();
            ViewBag.NextWindowChange = _timeWindowService.GetNextWindowChange()?.TotalMilliseconds;
            return View();
        }        
        public async Task<IActionResult> GetMachineIPs()
        {
            try
            {
                // Exclude ADMS push machines (SerialNumber != null) — they cannot be
                // accessed via ZKemKeeper DLL, so transfer source/destination is meaningless.
                var machines = await _dbcontext.AttendenceMachines
                    .Where(m => m.IsActive && (m.SerialNumber == null || m.SerialNumber == ""))
                    .Select(m => new { m.Id, m.IpAddress, m.Port, m.Location, m.Name })
                    .ToListAsync();

                // Value is the machine Id: several terminals can share one IP on different
                // ports, so an IP cannot identify a machine. The label shows IP:port so
                // users can tell the terminals apart.
                var result = machines.Select(m =>
                {
                    string displayName = (!string.IsNullOrWhiteSpace(m.Location) ? m.Location : m.Name) + " - " + m.IpAddress + ":" + m.Port;
                    return new
                    {
                        Value = m.Id.ToString(),
                        Label = displayName,
                        Ip = m.IpAddress,
                        Port = m.Port
                    };
                });

                _logger.LogInformation("GetMachineIPs returned {Count} machine(s).", machines.Count);
                return Json(result);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting machine list");
                return StatusCode(500, "Error getting machine IPs: " + ex.Message);
            }
        }
        // Endpoint to transfer employees
        [HttpPost]
        public async Task<IActionResult> TransferMultipleEmployees([FromBody] MultipleTransferRequest transferRequest)
        {
            try
            {
                if (!_timeWindowService.IsTransferWindowOpen())
                {
                    _logger.LogWarning("Transfer attempted outside allowed window");
                    return StatusCode(403, new
                    {
                        SuccessCount = 0,
                        FailCount = 0,
                        Message = _timeWindowService.GetTransferWindowMessage()
                    });
                }
                var userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
                if (string.IsNullOrEmpty(userId))
                {
                    return Unauthorized("User is not authenticated.");
                }
                if (transferRequest == null || !(transferRequest.SourceMachineId > 0))
                {
                    _logger.LogWarning("Transfer rejected: no SourceMachineId supplied.");
                    return BadRequest(new { SuccessCount = 0, FailCount = 0, Message = "Please select a source machine." });
                }

                var source = await _dbcontext.AttendenceMachines.AsNoTracking()
                    .FirstOrDefaultAsync(m => m.Id == transferRequest.SourceMachineId);
                if (source == null)
                {
                    _logger.LogWarning("Transfer rejected: source machine #{Id} not found.", transferRequest.SourceMachineId);
                    return BadRequest(new { SuccessCount = 0, FailCount = 0, Message = $"Source machine #{transferRequest.SourceMachineId} not found." });
                }

                var destIds = (transferRequest.DestinationMachineIds ?? new List<int>())
                    .Where(id => id > 0 && id != source.Id).Distinct().ToList();

                _logger.LogInformation(
                    "Transfer requested by {User}: source=#{SourceId} {SourceIP}:{SourcePort} destinations=[{DestIds}] allMachines={AllMachines} employees={EmpCount} allEmployees={AllEmployees}",
                    User.Identity?.Name, source.Id, source.IpAddress, source.Port, string.Join(",", destIds),
                    transferRequest.TransferAllMachines, transferRequest.Employees?.Count ?? 0, transferRequest.TransferAllEmployees);

                // Call the service
                using (var client = new HttpClient())
                {
                    client.Timeout = TimeSpan.FromMinutes(5);
                    var response = await client.PostAsJsonAsync("http://localhost:5000/api/transfer/", new
                    {
                        SourceMachineId = source.Id,
                        SourceIP = source.IpAddress,
                        SourcePort = source.Port,
                        DestinationMachineIds = destIds,
                        transferRequest.Employees,
                        transferRequest.TransferAllEmployees,
                        transferRequest.TransferAllMachines,
                        UserId = userId
                    });
                    var responseContent = await response.Content.ReadAsStringAsync();
                    _logger.LogInformation("Transfer from #{SourceId} finished: HTTP {Status} {Body}",
                        source.Id, (int)response.StatusCode, responseContent);
                    if (response.IsSuccessStatusCode)
                    {
                        return Content(responseContent, "application/json");
                    }
                    return StatusCode((int)response.StatusCode, responseContent);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during employee transfer");
                return StatusCode(500, new
                {
                    SuccessCount = 0,
                    FailCount = 0,
                    Message = $"Internal server error: {ex.Message}"
                });
            }
        }
        [HttpGet]
        public IActionResult CheckTransferWindow()
        {
            return Json(new
            {
                isOpen = _timeWindowService.IsTransferWindowOpen(),
                message = _timeWindowService.GetTransferWindowMessage(),
                nextCheckInMs = _timeWindowService.GetNextWindowChange()?.TotalMilliseconds ?? 30000
            });
        }
        [HttpGet]
        public IActionResult IsTransferWindowOpen()
        {
            return Json(_timeWindowService.IsTransferWindowOpen());
        }
        [HttpGet]
        public IActionResult GetTransferWindows()
        {
            try
            {
                var windows = _timeWindowService.GetAllWindows()
                    .Where(w => w.Kind == TimeWindowService.WindowKind.Transfer)
                    .Select(w => new
                    {
                        Start     = DateTime.Today.Add(w.Start).ToString("hh:mm tt"),
                        End       = DateTime.Today.Add(w.End  ).ToString("hh:mm tt"),
                        IsCurrent = w.IsCurrent
                    })
                    .ToList();

                return Json(windows);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting transfer windows");
                return StatusCode(500, "Error getting transfer schedule");
            }
        }        

        // Endpoint to fetch employees for specific machines (by machine Id)
        [HttpPost]
        public async Task<IActionResult> GetEmployees([FromBody] List<int> machineIds)
        {
            _logger.LogInformation("GetEmployees requested by {User} for machine Id(s) [{Ids}]",
                User.Identity?.Name, string.Join(",", machineIds ?? new List<int>()));
            if (machineIds == null || machineIds.Count == 0)
                return BadRequest("Please select a machine.");
            try
            {
                if (!_timeWindowService.IsTransferWindowOpen())
            {
                return StatusCode(403, new
                {
                    SuccessCount = 0,
                    FailCount = 0,
                    Message = _timeWindowService.GetTransferWindowMessage()
                });
            }
            using (var client = new HttpClient())
            {
                // Increase timeout to 5 minutes
                client.Timeout = TimeSpan.FromMinutes(5);
                try
                {
                    //Console.WriteLine($"Fetching employees for IPs: {string.Join(", ", machineIPs)}");
                    // Call the external API
                    var response = await client.PostAsJsonAsync("http://localhost:5000/api/employees/", new { MachineIds = machineIds });
                    var responseContent = await response.Content.ReadAsStringAsync();
                    _logger.LogInformation("GetEmployees for [{Ids}]: HTTP {Status}", string.Join(",", machineIds), (int)response.StatusCode);
                    //Console.WriteLine($"Response from Windows Service: {responseContent}");

                    if (response.IsSuccessStatusCode)
                    {
                        // Parse response using JObject
                        var jsonObject = JObject.Parse(responseContent);
                        // Ensure "employees" exists and is an array
                        if (jsonObject["employees"] is JArray employeesArray)
                        {
                            var employees = new List<object>();
                            // Loop through the "employees" array
                            foreach (var item in employeesArray)
                            {
                                // Check if item is another array (nested structure)
                                if (item is JArray nestedArray)
                                {
                                    employees.AddRange(nestedArray.Select(emp => new
                                    {
                                        EmpNo = (string)emp["EmpNo"],
                                        EmpName = (string?)emp["EmpName"]
                                    }));
                                }
                                else
                                {
                                    // Handle flat structure
                                    employees.Add(new
                                    {
                                        EmpNo = (string)item["EmpNo"],
                                        EmpName = (string?)item["EmpName"]
                                    });
                                }
                            }
                            _logger.LogInformation("GetEmployees for [{Ids}] returned {Count} employee(s).", string.Join(",", machineIds), employees.Count);
                            return Ok(employees);
                        }
                        _logger.LogWarning("GetEmployees for [{Ids}]: response had no 'employees' array: {Body}", string.Join(",", machineIds), responseContent);
                        return BadRequest("Invalid response format: 'employees' node missing or incorrect.");
                    }
                    else
                    {
                        _logger.LogWarning("GetEmployees for [{Ids}] failed: HTTP {Status} {Body}", string.Join(",", machineIds), (int)response.StatusCode, responseContent);
                        return StatusCode((int)response.StatusCode, $"Failed to fetch employees. Error: {responseContent}");
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "GetEmployees for [{Ids}] threw", string.Join(",", machineIds));
                    return StatusCode(500, $"Internal server error: {ex.Message}");
                }
            }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching employees");
                return StatusCode(500, $"Internal server error: {ex.Message}");
            }
        }       

        // Endpoint to delete employees from source machine
        [HttpPost]
        public async Task<IActionResult> DeleteEmployees([FromBody] DeleteEmployeesRequest request)
        {
            try
            {
                if (!_timeWindowService.IsTransferWindowOpen())
                {
                    return StatusCode(403, new
                    {
                        SuccessCount = 0,
                        FailCount = 0,
                        Message = _timeWindowService.GetTransferWindowMessage()
                    });
                }

                if (request == null || !(request.SourceMachineId > 0) || request.Employees == null || request.Employees.Count == 0)
                {
                    return BadRequest(new { SuccessCount = 0, FailCount = 0, Message = "A source machine and at least one employee are required." });
                }

                var source = await _dbcontext.AttendenceMachines.AsNoTracking()
                    .FirstOrDefaultAsync(m => m.Id == request.SourceMachineId);
                if (source == null)
                {
                    _logger.LogWarning("DeleteEmployees rejected: machine #{Id} not found.", request.SourceMachineId);
                    return BadRequest(new { SuccessCount = 0, FailCount = 0, Message = $"Machine #{request.SourceMachineId} not found." });
                }

                // Legacy rows without a MachineId can only be matched by IP. When that IP is
                // shared with other terminals they may belong to a sibling, so leave them.
                bool ipIsShared = await _dbcontext.AttendenceMachines
                    .CountAsync(m => m.IpAddress == source.IpAddress) > 1;

                _logger.LogInformation("DeleteEmployees requested by {User}: {Count} employee(s) from #{Id} '{Name}' {IP}:{Port} (ipShared={Shared})",
                    User.Identity?.Name, request.Employees.Count, source.Id, source.Name, source.IpAddress, source.Port, ipIsShared);

                int successCount = 0;
                int failCount = 0;
                var errors = new List<string>();

                foreach (var emp in request.Employees)
                {
                    try
                    {
                        using (var client = new HttpClient())
                        {
                            client.Timeout = TimeSpan.FromMinutes(2);
                            var response = await client.PostAsJsonAsync("http://localhost:5000/api/employees/delete/", new
                            {
                                EmployeeCode = emp.EmpNo,
                                MachineId = source.Id,
                                MachineIP = source.IpAddress,
                                MachinePort = source.Port
                            });

                            if (!response.IsSuccessStatusCode)
                            {
                                string body = await response.Content.ReadAsStringAsync();
                                failCount++;
                                errors.Add($"{emp.EmpNo}: {body}");
                                _logger.LogWarning("Delete API returned {Status} for {EmpNo} on #{Id} {IP}:{Port}: {Body}",
                                    (int)response.StatusCode, emp.EmpNo, source.Id, source.IpAddress, source.Port, body);
                                continue;
                            }

                            // Parse response to check device result
                            string respBody = await response.Content.ReadAsStringAsync();
                            bool apiSuccess = false;
                            try
                            {
                                using var doc = System.Text.Json.JsonDocument.Parse(respBody);
                                var root = doc.RootElement;
                                if (root.TryGetProperty("success", out var s))
                                    apiSuccess = s.GetBoolean();
                            }
                            catch { }

                            if (!apiSuccess)
                            {
                                failCount++;
                                errors.Add($"{emp.EmpNo}: device returned failure");
                                _logger.LogWarning("Delete of {EmpNo} on #{Id} {IP}:{Port}: device returned failure: {Body}",
                                    emp.EmpNo, source.Id, source.IpAddress, source.Port, respBody);
                                continue;
                            }
                        }

                        // Clean up any DB records for this employee on this machine
                        try
                        {
                            var enrollments = await _dbcontext.EmployeeEnrollments
                                .Where(e => e.EmployeeCode == emp.EmpNo &&
                                            (e.MachineId == source.Id ||
                                             (e.MachineId == null && !ipIsShared && e.MachineIP == source.IpAddress)))
                                .ToListAsync();
                            if (enrollments.Any())
                                _dbcontext.EmployeeEnrollments.RemoveRange(enrollments);

                            var bioLogs = await _dbcontext.Employee_Biometric_Log
                                .Where(b => b.EmpNo == emp.EmpNo &&
                                            (b.MachineId == source.Id ||
                                             (b.MachineId == null && !ipIsShared && b.MachineIP == source.IpAddress)))
                                .ToListAsync();
                            if (bioLogs.Any())
                                _dbcontext.Employee_Biometric_Log.RemoveRange(bioLogs);

                            await _dbcontext.SaveChangesAsync();
                            _logger.LogInformation("DB cleanup for {EmpNo} on #{Id}: removed {Enrollments} enrollment(s), {BioLogs} biometric log(s).",
                                emp.EmpNo, source.Id, enrollments.Count, bioLogs.Count);
                        }
                        catch (Exception dbEx)
                        {
                            _logger.LogWarning(dbEx, "DB cleanup failed for {EmpNo} on #{Id} {IP}:{Port}", emp.EmpNo, source.Id, source.IpAddress, source.Port);
                        }

                        successCount++;
                        _logger.LogInformation("Deleted employee {EmpNo} from device #{Id} {IP}:{Port}", emp.EmpNo, source.Id, source.IpAddress, source.Port);
                    }
                    catch (Exception ex)
                    {
                        failCount++;
                        errors.Add($"{emp.EmpNo}: {ex.Message}");
                        _logger.LogError(ex, "Delete failed for {EmpNo} on #{Id} {IP}:{Port}", emp.EmpNo, source.Id, source.IpAddress, source.Port);
                    }
                }

                string summary = $"[SUMMARY] Success: {successCount}, Failed: {failCount}.";
                if (errors.Any())
                    summary += " Errors: " + string.Join("; ", errors);

                return Ok(new { SuccessCount = successCount, FailCount = failCount, Message = summary });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during employee deletion");
                return StatusCode(500, new
                {
                    SuccessCount = 0,
                    FailCount = 0,
                    Message = $"Internal server error: {ex.Message}"
                });
            }
        }

        // Model for multiple transfer request
        // Machines are identified by Id: several terminals can share one IP on different ports.
        public class MultipleTransferRequest
        {
            public int? SourceMachineId { get; set; }
            public List<int>? DestinationMachineIds { get; set; }
            public List<EmployeeTransfer> Employees { get; set; }
            public bool TransferAllEmployees { get; set; }
            public bool TransferAllMachines { get; set; }
        }

        public class EmployeeTransfer
        {
            public string EmpNo { get; set; }
            public string? EmpName { get; set; }
        }

        public class DeleteEmployeesRequest
        {
            public int? SourceMachineId { get; set; }
            public List<EmployeeTransfer> Employees { get; set; }
        }
    }
}