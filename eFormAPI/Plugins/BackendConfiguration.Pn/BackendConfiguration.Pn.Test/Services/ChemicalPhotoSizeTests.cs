// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System;
using BackendConfiguration.Pn.Services.ChemicalInventoryService;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// The one photo size rule shared by ChemicalInventoryService, ChemicalsGrpcService
/// (while the upload stream is read) and ChemicalsController (before the form file is read).
/// </summary>
[TestFixture]
public class ChemicalPhotoSizeTests
{
    [TestCase(1)]
    [TestCase(ChemicalInventoryService.MaxPhotoBytes)]
    public void EnsurePhotoSize_AcceptsOneByteUpToTheLimit(long length) =>
        Assert.DoesNotThrow(() => ChemicalInventoryService.EnsurePhotoSize(length));

    [TestCase(0)]
    [TestCase(-1)]
    public void EnsurePhotoSize_RefusesAnEmptyPhoto(long length) =>
        Assert.That(() => ChemicalInventoryService.EnsurePhotoSize(length),
            Throws.InstanceOf<ArgumentException>().With.Message.EqualTo("The photo is empty."));

    [Test]
    public void EnsurePhotoSize_RefusesAPhotoOverTheLimit() =>
        Assert.That(() => ChemicalInventoryService.EnsurePhotoSize(ChemicalInventoryService.MaxPhotoBytes + 1L),
            Throws.InstanceOf<ArgumentException>().With.Message.EqualTo("The photo exceeds 20 MB."));

    [Test]
    public void EnsurePhotoWithinLimit_AllowsAnEmptyPrefix_ButNotOneByteOver()
    {
        Assert.DoesNotThrow(() => ChemicalInventoryService.EnsurePhotoWithinLimit(0));
        Assert.That(() => ChemicalInventoryService.EnsurePhotoWithinLimit(ChemicalInventoryService.MaxPhotoBytes + 1L),
            Throws.InstanceOf<ArgumentException>().With.Message.EqualTo("The photo exceeds 20 MB."));
    }
}
