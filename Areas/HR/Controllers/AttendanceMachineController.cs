using ClosedXML.Excel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using ServiceHub.Areas.HR.Models;
using ServiceHub.Data;
using System.Security.Claims;

namespace ServiceHub.Areas.HR.Controllers
{
    [Area("HR")]
    [Authorize]
    public class AttendanceMachineController : Controller
    {
        private readonly ServiceHubContext _dbcontext;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<AttendanceMachineController> _logger;
        public AttendanceMachineController(ServiceHubContext context,
            IHttpClientFactory httpClientFactory,
            ILogger<AttendanceMachineController> logger)
        {
            _dbcontext = context;
            _httpClientFactory = httpClientFactory;
            _logger = logger;
        }

        public async Task<IActionResult> Index()
        {
            return View(await _dbcontext.AttendenceMachines.ToListAsync());
        }

        [HttpPost]
        public async Task<IActionResult> GetAttendanceMachines()
        {
            var request = HttpContext.Request.Form;
            // DataTables parameters
            var draw = request["draw"].FirstOrDefault();
            var start = request["start"].FirstOrDefault();
            var length = request["length"].FirstOrDefault();
            var searchValue = request["search[value]"].FirstOrDefault();
            var sortColumn = request["columns[" + request["order[0][column]"].FirstOrDefault() + "][name]"].FirstOrDefault();
            var sortDirection = request["order[0][dir]"].FirstOrDefault();
            int pageSize = length != null ? Convert.ToInt32(length) : 10;
            int skip = start != null ? Convert.ToInt32(start) : 0;
            // Query data from the database
            var query = _dbcontext.AttendenceMachines.AsQueryable();
            // Apply search filter
            if (!string.IsNullOrEmpty(searchValue))
            {
                var search = searchValue.ToLower();
                query = query.Where(m => m.Name.Contains(searchValue) || m.IpAddress.Contains(searchValue) || (m.Description ?? "").Contains(searchValue) ||(m.Location ?? "").Contains(searchValue) || (search == "yes" && m.IsActive) ||  (search == "no" && !m.IsActive) || (search == "all" && m.IsFetchAll) || (search == "latest" && !m.IsFetchAll)
                );
            }

            // Apply sorting
            if (!string.IsNullOrEmpty(sortColumn))
            {
                switch (sortColumn)
                {
                    case "name":
                        query = sortDirection == "asc" ? query.OrderBy(m => m.Name) : query.OrderByDescending(m => m.Name);
                        break;
                    case "ipAddress":
                        query = sortDirection == "asc" ? query.OrderBy(m => m.IpAddress) : query.OrderByDescending(m => m.IpAddress);
                        break;
                    case "port":
                        query = sortDirection == "asc" ? query.OrderBy(m => m.Port) : query.OrderByDescending(m => m.Port);
                        break;
                    case "description":
                        query = sortDirection == "asc" ? query.OrderBy(m => m.Description) : query.OrderByDescending(m => m.Description);
                        break;
                    case "location":
                        query = sortDirection == "asc" ? query.OrderBy(m => m.Location) : query.OrderByDescending(m => m.Location);
                        break;
                    case "isActive":
                        query = sortDirection == "asc" ? query.OrderBy(m => m.IsActive) : query.OrderByDescending(m => m.IsActive);
                        break;
                    case "isFetchAll":
                        query = sortDirection == "asc" ? query.OrderBy(m => m.IsFetchAll) : query.OrderByDescending(m => m.IsFetchAll);
                        break;
                }
            }

            // Get total records count
            int totalRecords = await query.CountAsync();
            // Paginate data
            var data = await query
                .Skip(skip)
                .Take(pageSize)
                .Select(m => new
                {
                    id = m.Id,
                    name = m.Name,
                    ipAddress = m.IpAddress,
                    port = m.Port,
                    description = m.Description,
                    location = m.Location,
                    serialNumber = m.SerialNumber,
                    isActive = m.IsActive,
                    isFetchAll = m.IsFetchAll,
                    isPushMode = m.SerialNumber != null && m.SerialNumber != ""
                })
                .ToListAsync();
            // Return JSON response
            return Json(new
            {
                draw = draw,
                recordsTotal = totalRecords,
                recordsFiltered = totalRecords,
                data = data
            });
        }
        private async Task PopulateStoreDropdown(int? selectedStoreId = null)
        {
            ViewBag.Stores = new SelectList(await _dbcontext.Stores.Where(s => s.IsActive).OrderBy(s => s.StoreName).ToListAsync(), "Id", "StoreName", selectedStoreId);
        }
        public async Task<IActionResult> Create()
        {
            await PopulateStoreDropdown();
            return View();
        }
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create([Bind("Id,Name,IpAddress,Port,IsActive,IsFetchAll,SerialNumber,Location,Description,DeviceModel,StoreId,CreatedAt,LastUpdated")] AttendanceMachine attendanceMachine)
        {   
            // Guard against null model binding
            if (attendanceMachine == null)
            {
                return BadRequest();
            }
            if (ModelState.IsValid)
            {
                if (attendanceMachine.Port < 1 || attendanceMachine.Port > 65535)
                {
                    ModelState.AddModelError("Port", "Port must be between 1 and 65535.");
                    await PopulateStoreDropdown(attendanceMachine.StoreId);
                    return View(attendanceMachine);
                }
                if (await EndpointInUseAsync(attendanceMachine.IpAddress, attendanceMachine.Port, excludeId: null))
                {
                    _logger.LogWarning("Create machine rejected: {IP}:{Port} is already registered.", attendanceMachine.IpAddress, attendanceMachine.Port);
                    ModelState.AddModelError("Port", $"Another machine is already registered at {attendanceMachine.IpAddress}:{attendanceMachine.Port}. Machines may share an IP, but each needs its own port.");
                    await PopulateStoreDropdown(attendanceMachine.StoreId);
                    return View(attendanceMachine);
                }
                attendanceMachine.CreatedAt = DateTime.UtcNow;
                _dbcontext.AttendenceMachines.Add(attendanceMachine);
                await _dbcontext.SaveChangesAsync();
                _logger.LogInformation("Machine created: #{Id} '{Name}' {IP}:{Port} by {User}",
                    attendanceMachine.Id, attendanceMachine.Name, attendanceMachine.IpAddress, attendanceMachine.Port, User.Identity?.Name);
                return RedirectToAction(nameof(Index));
            }
            await PopulateStoreDropdown(attendanceMachine.StoreId);
            return View(attendanceMachine);
        }

        /// <summary>
        /// Several terminals may sit behind one IP (NAT / port forwarding) on different
        /// ports, but an IP + port pair must belong to exactly one machine — otherwise the
        /// service cannot tell which terminal a request is for.
        /// </summary>
        private async Task<bool> EndpointInUseAsync(string ip, int port, int? excludeId)
        {
            if (string.IsNullOrWhiteSpace(ip)) return false;
            string trimmed = ip.Trim();
            return await _dbcontext.AttendenceMachines.AnyAsync(m =>
                m.IpAddress == trimmed && m.Port == port && (excludeId == null || m.Id != excludeId));
        }
        public async Task<IActionResult> Edit(int? id)
        {
            if (id == null)
            {
                return NotFound();
            }
            var attendanceMachine = await _dbcontext.AttendenceMachines.FindAsync(id);
            if (attendanceMachine == null)
            {
                return NotFound();
            }
            await PopulateStoreDropdown(attendanceMachine.StoreId);
            return View(attendanceMachine);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(int id, [Bind("Id,Name,IpAddress,Port,IsActive,IsFetchAll,SerialNumber,Location,Description,DeviceModel,StoreId,CreatedAt,LastUpdated")] AttendanceMachine attendanceMachine)
        {
            // Guard against null model binding
            if (attendanceMachine == null)
            {
                return NotFound();
            }
            if (id != attendanceMachine.Id)
            {
                return NotFound();
            }
            if (ModelState.IsValid)
            {
                try
                {
                    if (attendanceMachine.Port < 1 || attendanceMachine.Port > 65535)
                    {
                        ModelState.AddModelError("Port", "Port must be between 1 and 65535.");
                        await PopulateStoreDropdown(attendanceMachine.StoreId);
                        return View(attendanceMachine);
                    }
                    if (await EndpointInUseAsync(attendanceMachine.IpAddress, attendanceMachine.Port, excludeId: attendanceMachine.Id))
                    {
                        _logger.LogWarning("Edit machine #{Id} rejected: {IP}:{Port} is already registered to another machine.",
                            attendanceMachine.Id, attendanceMachine.IpAddress, attendanceMachine.Port);
                        ModelState.AddModelError("Port", $"Another machine is already registered at {attendanceMachine.IpAddress}:{attendanceMachine.Port}. Machines may share an IP, but each needs its own port.");
                        await PopulateStoreDropdown(attendanceMachine.StoreId);
                        return View(attendanceMachine);
                    }
                    attendanceMachine.LastUpdated = DateTime.UtcNow;
                    _dbcontext.Update(attendanceMachine);
                    await _dbcontext.SaveChangesAsync();
                    _logger.LogInformation("Machine updated: #{Id} '{Name}' {IP}:{Port} by {User}",
                        attendanceMachine.Id, attendanceMachine.Name, attendanceMachine.IpAddress, attendanceMachine.Port, User.Identity?.Name);
                }
                catch (DbUpdateConcurrencyException)
                {
                    if (!AttendanceMachineExists(attendanceMachine.Id))
                    {
                        return NotFound();
                    }
                    else
                    {
                        throw;
                    }
                }
                return RedirectToAction(nameof(Index));
            }
            await PopulateStoreDropdown(attendanceMachine.StoreId);
            return View(attendanceMachine);
        }
        private bool AttendanceMachineExists(int id)
        {
            return _dbcontext.AttendenceMachines.Any(e => e.Id == id);
        }
        // ---------------------------------------------------------------
        //  BULK FORMAT MACHINES  (Admin only)
        // ---------------------------------------------------------------
        [HttpPost]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> FormatMachines([FromBody] BulkFormatRequest request)
        {
            if (request == null || request.Machines == null || !request.Machines.Any())
                return BadRequest(new { success = false, message = "No machines provided." });

            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
            var userName = User.Identity?.Name ?? "";
            var results = new List<object>();
            _logger.LogInformation("BulkFormat requested by {User} for {Count} machine(s): {Machines}", userName, request.Machines.Count,
                string.Join(", ", request.Machines.Select(m => $"#{m.MachineId?.ToString() ?? "-"} {m.MachineIP ?? "-"}")));
            foreach (var item in request.Machines)
            {
                var (machine, lookupError) = await ResolveMachineAsync(item.MachineId, item.MachineIP);
                if (machine == null)
                {
                    _logger.LogWarning("BulkFormat skipped #{Id} {IP}: {Error}", item.MachineId, item.MachineIP, lookupError);
                    results.Add(new { machineIP = item.MachineIP, machineName = item.MachineIP ?? $"#{item.MachineId}", success = false, message = lookupError });
                    continue;
                }
                item.MachineIP = machine.IpAddress;
                string machineName = machine.Name ?? machine.IpAddress;
                bool success = false;
                string message = "";
                try
                {
                    var client = _httpClientFactory.CreateClient("EmployeeApi");
                    var payload = new { MachineId = machine.Id, MachineIP = machine.IpAddress, MachinePort = machine.Port, UserId = userId, UserName = userName };
                    _logger.LogInformation("BulkFormat sending format for #{Id} '{Name}' {IP}:{Port}", machine.Id, machine.Name, machine.IpAddress, machine.Port);
                    HttpResponseMessage response;
                    string responseBody;
                    try
                    {
                        response = await client.PostAsJsonAsync("api/format", payload);
                        responseBody = await response.Content.ReadAsStringAsync();
                        success = response.IsSuccessStatusCode;
                        message = responseBody;
                        try
                        {
                            using var doc = System.Text.Json.JsonDocument.Parse(responseBody ?? "{}");
                            var root = doc.RootElement;
                            if (root.TryGetProperty("message", out var msg)) message = msg.GetString() ?? message;
                            if (root.TryGetProperty("success", out var succ)) success = succ.GetBoolean();
                        }
                        catch { /* keep raw */ }
                    }
                    catch (Exception httpEx)
                    {
                        _logger.LogError(httpEx, "HTTP request failed for BulkFormatMachine #{Id} {IP}:{Port}", machine.Id, machine.IpAddress, machine.Port);
                        success = false;
                        message = $"Windows service unreachable: {httpEx.Message}";
                    }
                    _logger.LogInformation("BulkFormat result for #{Id} {IP}:{Port}: success={Success} message={Message}",
                        machine.Id, machine.IpAddress, machine.Port, success, message);
                    // Audit log
                    if (machine != null)
                    {
                        _dbcontext.MachineFormatLogs.Add(new MachineFormatLog
                        {
                            MachineId = machine.Id,
                            MachineIP = item.MachineIP,
                            MachineName = machineName,
                            Status = success ? "Success" : "Failed",
                            ErrorMessage = success ? null : message,
                            RequestedByUserId = userId,
                            RequestedByUserName = userName,
                            RequestedAt = DateTime.Now,
                            ExecutedAt = DateTime.Now
                        });
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "BulkFormatMachine failed for #{Id} {IP}", machine.Id, item.MachineIP);
                    success = false;
                    message = "Internal error.";
                }

                results.Add(new { machineIP = $"{machine.IpAddress}:{machine.Port}", machineName, success, message });
            }
            await _dbcontext.SaveChangesAsync();
            return Json(new { results });
        }
        public class BulkFormatRequest
        {
            public List<FormatMachineApiRequest> Machines { get; set; } = new();
        }

        // ---------------------------------------------------------------
        //  FORMAT MACHINE  (Admin only)
        // ---------------------------------------------------------------
        [HttpPost]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> FormatMachine([FromBody] FormatMachineApiRequest request)
        {
            if (request == null || (string.IsNullOrWhiteSpace(request.MachineIP) && !(request.MachineId > 0)))
                return BadRequest(new { success = false, message = "MachineId (or MachineIP) is required." });

            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
            var userName = User.Identity?.Name ?? "";
            _logger.LogInformation("FormatMachine requested by {User} for #{Id} {IP}", userName, request.MachineId, request.MachineIP);

            // Format wipes the device, so the target must be identified exactly: by Id, or by
            // an IP that belongs to only one machine. Several terminals can share one IP.
            var (machine, lookupError) = await ResolveMachineAsync(request.MachineId, request.MachineIP);
            if (machine == null)
            {
                _logger.LogWarning("FormatMachine refused for #{Id} {IP}: {Error}", request.MachineId, request.MachineIP, lookupError);
                return BadRequest(new { success = false, message = lookupError });
            }

            try
            {
                var client = _httpClientFactory.CreateClient("EmployeeApi");
                var payload = new
                {
                    MachineId = machine.Id,
                    MachineIP = machine.IpAddress,
                    MachinePort = machine.Port,
                    UserId = userId,
                    UserName = userName
                };
                _logger.LogInformation("FormatMachine sending format for #{Id} '{Name}' {IP}:{Port}", machine.Id, machine.Name, machine.IpAddress, machine.Port);

                HttpResponseMessage response;
                string responseBody = null;
                try
                {
                    response = await client.PostAsJsonAsync("api/format", payload);
                    responseBody = await response.Content.ReadAsStringAsync();
                }
                catch (Exception httpEx)
                {
                    _logger.LogError(httpEx, "HTTP request to Windows service failed for FormatMachine #{Id} {IP}:{Port}", machine.Id, machine.IpAddress, machine.Port);

                    // Log failure in DB even when service is unreachable
                    _dbcontext.MachineFormatLogs.Add(new MachineFormatLog
                    {
                        MachineId = machine.Id,
                        MachineIP = machine.IpAddress,
                        MachineName = machine.Name,
                        Status = "Failed",
                        ErrorMessage = $"Windows service unreachable: {httpEx.Message}",
                        RequestedByUserId = userId,
                        RequestedByUserName = userName,
                        RequestedAt = DateTime.Now,
                        ExecutedAt = DateTime.Now
                    });
                    await _dbcontext.SaveChangesAsync();

                    return StatusCode(502, new { success = false, message = "Failed to contact Windows service." });
                }

                bool success = response.IsSuccessStatusCode;
                string message = responseBody;

                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(responseBody ?? "{}");
                    var root = doc.RootElement;
                    if (root.TryGetProperty("message", out var msg))
                        message = msg.GetString();
                    if (root.TryGetProperty("success", out var succ))
                        success = succ.GetBoolean();
                }
                catch { /* keep raw response */ }

                _logger.LogInformation("FormatMachine result for #{Id} {IP}:{Port}: HTTP {Status} success={Success} message={Message}",
                    machine.Id, machine.IpAddress, machine.Port, (int)response.StatusCode, success, message);

                // Log in ASP.NET Core DB as well (audit trail)
                _dbcontext.MachineFormatLogs.Add(new MachineFormatLog
                {
                    MachineId = machine.Id,
                    MachineIP = machine.IpAddress,
                    MachineName = machine.Name,
                    Status = success ? "Success" : "Failed",
                    ErrorMessage = success ? null : message,
                    RequestedByUserId = userId,
                    RequestedByUserName = userName,
                    RequestedAt = DateTime.Now,
                    ExecutedAt = DateTime.Now
                });
                await _dbcontext.SaveChangesAsync();

                return Json(new { success, message });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "FormatMachine failed for #{Id} {IP}:{Port}", machine.Id, machine.IpAddress, machine.Port);
                return StatusCode(500, new { success = false, message = "Internal error." });
            }
        }

        /// <summary>
        /// Finds the machine a portal request means. MachineId wins; an IP alone is accepted
        /// only when exactly one active machine uses it.
        /// </summary>
        private async Task<(AttendanceMachine? Machine, string Error)> ResolveMachineAsync(int? machineId, string? machineIp)
        {
            if (machineId is > 0)
            {
                var byId = await _dbcontext.AttendenceMachines.AsNoTracking().FirstOrDefaultAsync(m => m.Id == machineId);
                if (byId == null)
                    return (null, $"Machine #{machineId} was not found.");
                _logger.LogInformation("Resolved machine #{Id} -> '{Name}' {IP}:{Port}", byId.Id, byId.Name, byId.IpAddress, byId.Port);
                return (byId, "");
            }

            if (string.IsNullOrWhiteSpace(machineIp))
                return (null, "MachineId or MachineIP is required.");

            string ip = machineIp.Trim();
            var matches = await _dbcontext.AttendenceMachines.AsNoTracking()
                .Where(m => m.IpAddress == ip && m.IsActive)
                .ToListAsync();
            if (matches.Count == 1)
            {
                _logger.LogInformation("Resolved machine by unique IP {IP} -> #{Id}:{Port}", ip, matches[0].Id, matches[0].Port);
                return (matches[0], "");
            }
            if (matches.Count == 0)
                return (null, $"No active machine is registered with IP {ip}.");

            _logger.LogWarning("IP {IP} is shared by {Count} machines ({Ports}) — request without MachineId refused.",
                ip, matches.Count, string.Join(", ", matches.Select(m => $"#{m.Id}:{m.Port}")));
            return (null, $"IP {ip} is shared by {matches.Count} machines (ports {string.Join(", ", matches.Select(m => m.Port))}). Refresh the page and try again.");
        }
        // ---------------------------------------------------------------
        //  FORMAT LOGS  (Admin only)
        // ---------------------------------------------------------------
        [HttpGet]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> GetFormatLogs(int machineId)
        {
            var logs = await _dbcontext.MachineFormatLogs
                .Where(l => l.MachineId == machineId)
                .OrderByDescending(l => l.RequestedAt)
                .Take(20)
                .Select(l => new
                {
                    l.Id,
                    l.Status,
                    l.ErrorMessage,
                    l.RequestedByUserName,
                    requestedAt = l.RequestedAt.ToString("yyyy-MM-dd HH:mm:ss")
                })
                .ToListAsync();
            return Json(logs);
        }
        public class FormatMachineApiRequest
        {
            public int? MachineId { get; set; }
            public string? MachineIP { get; set; }
        }
       
        [HttpGet]
        public async Task<IActionResult> ExportAttendanceMachines(string search = null, string sortColumn = null, string sortDirection = null)
        {
            var query = _dbcontext.AttendenceMachines.AsQueryable();

            // Apply search filter
            if (!string.IsNullOrEmpty(search))
            {
                var searchValue = search.ToLower();
                query = query.Where(m =>
                    m.Name.Contains(searchValue) ||
                    m.IpAddress.Contains(searchValue) ||
                    (m.Description ?? "").Contains(searchValue) ||
                    (m.Location ?? "").Contains(searchValue) ||
                    (search == "yes" && m.IsActive) ||
                    (search == "no" && !m.IsActive) ||
                    (search == "all" && m.IsFetchAll) ||
                    (search == "latest" && !m.IsFetchAll)
                );
            }

            // Apply sorting
            if (!string.IsNullOrEmpty(sortColumn))
            {
                switch (sortColumn)
                {
                    case "name":
                        query = sortDirection == "asc" ? query.OrderBy(m => m.Name) : query.OrderByDescending(m => m.Name);
                        break;
                    case "ipAddress":
                        query = sortDirection == "asc" ? query.OrderBy(m => m.IpAddress) : query.OrderByDescending(m => m.IpAddress);
                        break;
                    case "port":
                        query = sortDirection == "asc" ? query.OrderBy(m => m.Port) : query.OrderByDescending(m => m.Port);
                        break;
                    case "description":
                        query = sortDirection == "asc" ? query.OrderBy(m => m.Description) : query.OrderByDescending(m => m.Description);
                        break;
                    case "location":
                        query = sortDirection == "asc" ? query.OrderBy(m => m.Location) : query.OrderByDescending(m => m.Location);
                        break;
                    case "isActive":
                        query = sortDirection == "asc" ? query.OrderBy(m => m.IsActive) : query.OrderByDescending(m => m.IsActive);
                        break;
                    case "isFetchAll":
                        query = sortDirection == "asc" ? query.OrderBy(m => m.IsFetchAll) : query.OrderByDescending(m => m.IsFetchAll);
                        break;
                }
            }

            // Fetch all filtered records
            var records = await query.Select(m => new
            {
                Id = m.Id,
                Name = m.Name,
                IpAddress = m.IpAddress,
                Port = m.Port,
                Description = m.Description,
                Location = m.Location,
                IsActive = m.IsActive ? "Yes" : "No",
                IsFetchAll = m.IsFetchAll ? "All" : "Latest"
            }).ToListAsync();


            // Generate Excel file
            using (var workbook = new XLWorkbook())
            {
                IXLWorksheet worksheet = workbook.Worksheets.Add("Attendance Machines");

                // Headers
                worksheet.Cell(1, 1).Value = "ID";
                worksheet.Cell(1, 2).Value = "Name";
                worksheet.Cell(1, 3).Value = "IP Address";
                worksheet.Cell(1, 4).Value = "Port";
                worksheet.Cell(1, 5).Value = "Description";
                worksheet.Cell(1, 6).Value = "Location";
                worksheet.Cell(1, 7).Value = "Active";
                worksheet.Cell(1, 8).Value = "Fetch Records";

                int row = 2;
                foreach (var record in records)
                {
                    worksheet.Cell(row, 1).Value = record.Id;
                    worksheet.Cell(row, 2).Value = record.Name;
                    worksheet.Cell(row, 3).Value = record.IpAddress;
                    worksheet.Cell(row, 4).Value = record.Port;
                    worksheet.Cell(row, 5).Value = record.Description;
                    worksheet.Cell(row, 6).Value = record.Location;
                    worksheet.Cell(row, 7).Value = record.IsActive;
                    worksheet.Cell(row, 8).Value = record.IsFetchAll;

                    row++;
                }

                using (var stream = new MemoryStream())
                {
                    workbook.SaveAs(stream);
                    var content = stream.ToArray();
                    return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "AttendanceMachinesRecord.xlsx");
                }
            }
        }
    }
}
