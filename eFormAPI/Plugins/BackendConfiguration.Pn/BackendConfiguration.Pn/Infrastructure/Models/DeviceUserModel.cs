/*
The MIT License (MIT)

Copyright (c) 2007 - 2021 Microting A/S

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/

#nullable enable
using System;
using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

namespace BackendConfiguration.Pn.Infrastructure.Models;

public class DeviceUserModel
{
    public int SiteMicrotingUid { get; set; }
    public int SiteId { get; set; }
    public int? SiteUid { get; set; }
    public string SiteName { get; set; } = null!;
    public string PropertyNames { get; set; } = "";
    public List<int> PropertyIds { get; set; } = [];
    public string UserFirstName { get; set; } = null!;
    public string UserLastName { get; set; } = null!;
    public int LanguageId { get; set; }
    public string Language { get; set; } = null!;
    public string LanguageCode { get; set; } = null!;
    public bool? TimeRegistrationEnabled { get; set; }
    public bool EnableMobileAccess { get; set; }
    // minutes from midnight for the start of the shift (0-1440) monday
    public int? StartMonday { get; set; }
    // minutes from midnight for the end of the shift (0-1440) monday
    public int? EndMonday { get; set; }
    // minutes of break for the shift (0-1440) monday
    public int? BreakMonday { get; set; }
    // minutes from midnight for the start of the shift (0-1440) tuesday
    public int? StartTuesday { get; set; }
    // minutes from midnight for the end of the shift (0-1440) tuesday
    public int? EndTuesday { get; set; }
    // minutes of break for the shift (0-1440) tuesday
    public int? BreakTuesday { get; set; }
    // minutes from midnight for the start of the shift (0-1440) wednesday
    public int? StartWednesday { get; set; }
    // minutes from midnight for the end of the shift (0-1440) wednesday
    public int? EndWednesday { get; set; }
    // minutes of break for the shift (0-1440) wednesday
    public int? BreakWednesday { get; set; }
    // minutes from midnight for the start of the shift (0-1440) thursday
    public int? StartThursday { get; set; }
    // minutes from midnight for the end of the shift (0-1440) thursday
    public int? EndThursday { get; set; }
    // minutes of break for the shift (0-1440) thursday
    public int? BreakThursday { get; set; }
    // minutes from midnight for the start of the shift (0-1440) friday
    public int? StartFriday { get; set; }
    // minutes from midnight for the end of the shift (0-1440) friday
    public int? EndFriday { get; set; }
    // minutes of break for the shift (0-1440) friday
    public int? BreakFriday { get; set; }
    // minutes from midnight for the start of the shift (0-1440) saturday
    public int? StartSaturday { get; set; }
    // minutes from midnight for the end of the shift (0-1440) saturday
    public int? EndSaturday { get; set; }
    // minutes of break for the shift (0-1440) saturday
    public int? BreakSaturday { get; set; }
    // minutes from midnight for the start of the shift (0-1440) sunday
    public int? StartSunday { get; set; }
    // minutes from midnight for the end of the shift (0-1440) sunday
    public int? EndSunday { get; set; }
    // minutes of break for the shift (0-1440) sunday
    public int? BreakSunday { get; set; }
    public bool? TaskManagementEnabled { get; set; }
    public int? CustomerNo { get; set; }
    public int? OtpCode { get; set; }
    public int? UnitId { get; set; }
    public int? WorkerUid { get; set; }
    public bool IsLocked { get; set; }
    public bool IsBackendUser { get; set; }
    public bool HasWorkOrdersAssigned { get; set; }
    public List<WorkorderCase> WorkOrderCases { get; set; }
    public bool ArchiveEnabled { get; set; }
    public bool WebAccessEnabled { get; set; }

    /// <summary>
    /// In: null = unchanged; true/false grant or revoke Leder on this worker's site, applied only for an admin caller and
    /// ignored otherwise. Out: whether the worker's site has a live flag (always true or false).
    /// </summary>
    public bool? IsLeader { get; set; }

    // Out only (ignored in) from here to CanEditWorkerTags.

    /// <summary>This plugin manages the resolved login's groups; false when there is none. Shown for context; it gates nothing.</summary>
    public bool LoginIsManaged { get; set; }

    /// <summary>The resolved login has the admin role or is in "eForm admins"; shown for context, it does not gate the Leder toggle.</summary>
    public bool IsAdminLogin { get; set; }

    /// <summary>A login was resolved for this worker (not for a placeholder address), so "Set password" has a target.</summary>
    public bool HasLogin { get; set; }

    /// <summary>
    /// What api/account/change-password-admin takes as its <c>email</c> for this worker's login: the synthetic address of
    /// a phone-only login (resolved by FindByEmailAsync, no rename), else its UserName. Never displayed; null without a
    /// login.
    /// </summary>
    public string? LoginKey { get; set; }

    /// <summary>The caller may toggle Leder.</summary>
    public bool CanSetLeder { get; set; }

    /// <summary>The caller may change worker tags.</summary>
    public bool CanEditWorkerTags { get; set; }
    public string Manufacturer { get; set; } = "";
    public string Model { get; set; } = "";
    public string Os { get; set; } = "";
    public string OsVersion { get; set; } = "";

    public string Version { get; set; } = "";

    // Per-app access + last reported version, one per Medarbejdere column (#1335).
    // Filled by IndexDeviceUser only; ignored on create/update.
    public AppInstallModel ComplianceApp { get; set; } = new();
    public AppInstallModel AdHocApp { get; set; } = new();
    public AppInstallModel TimeApp { get; set; } = new();
    public AppInstallModel ArchiveApp { get; set; } = new();
    public AppInstallModel ChemistryApp { get; set; } = new();
    public AppInstallModel HalebidApp { get; set; } = new();

    public string PinCode { get; set; } = null!;

    public string EmployeeNo { get; set; } = null!;

    public string? WorkerEmail { get; set; }
    public string? PhoneNumber { get; set; }
    public DateTime? CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public bool Resigned { get; set; }
    public DateTime ResignedAtDate { get; set; }

    public List<int> Tags { get; set; } = [];

    // Time registration specific settings
    public bool? UseGoogleSheetAsDefault { get; set; }
    public bool? UseOnlyPlanHours { get; set; }
    public bool? AutoBreakCalculationActive { get; set; }
    public bool? AllowPersonalTimeRegistration { get; set; }
    public bool? AllowEditOfRegistrations { get; set; }
    public bool? UsePunchClock { get; set; }
    public bool? UsePunchClockWithAllowRegisteringInHistory { get; set; }
    public bool? OverMidnight { get; set; }
    public bool? AllowAcceptOfPlannedHours { get; set; }
    public bool? DaysBackInTimeAllowedEditingEnabled { get; set; }
    public int? DaysBackInTimeAllowedEditing { get; set; }
    public bool? ThirdShiftActive { get; set; }
    public bool? FourthShiftActive { get; set; }
    public bool? FifthShiftActive { get; set; }
    public bool? IsManager { get; set; }
    public List<int> ManagingTagIds { get; set; } = [];
    public int? PayRuleSetId { get; set; }
    /// <summary>
    /// Accepted for wire compatibility with older clients but NOT read by any server path:
    /// create hardcodes UseOneMinuteIntervals to true, and every site runs on 1-minute
    /// intervals, so the web modal no longer offers or sends it
    /// (eform-angular-timeplanning-plugin #1740). Do not wire this back up.
    /// </summary>
    public bool? UseOneMinuteIntervals { get; set; }

    public static implicit operator DeviceUserModel(Microting.EformAngularFrontendBase.Infrastructure.Data.Models.DeviceUserModel model)
    {
        return new DeviceUserModel
        {
            SiteMicrotingUid = model.Id,
            LanguageId = model.Language,
            LanguageCode = model.LanguageCode,
            TimeRegistrationEnabled = null,
            UserFirstName = model.UserFirstName,
            UserLastName = model.UserLastName
        };
    }

    public static implicit operator Microting.EformAngularFrontendBase.Infrastructure.Data.Models.DeviceUserModel(DeviceUserModel model)
    {

        return new Microting.EformAngularFrontendBase.Infrastructure.Data.Models.DeviceUserModel
        {
            Id = model.SiteMicrotingUid,
            Language = model.LanguageId,
            LanguageCode = model.LanguageCode,
            UserFirstName = model.UserFirstName,
            UserLastName = model.UserLastName
        };
    }
}