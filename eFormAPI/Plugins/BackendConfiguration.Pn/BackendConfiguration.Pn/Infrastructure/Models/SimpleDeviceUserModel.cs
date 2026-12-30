// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System.Collections.Generic;

namespace BackendConfiguration.Pn.Infrastructure.Models;

public class SimpleDeviceUserModel
{
    public int SiteMicrotingUid { get; set; }

    public string PinCode { get; set; }

    public string EmployeeNo { get; set; }
}