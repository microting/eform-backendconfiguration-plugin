/*
The MIT License (MIT)

Copyright (c) 2007 - 2026 Microting A/S

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.
*/

namespace BackendConfiguration.Pn.Test.Services;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.TaskTranslation;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using NUnit.Framework;

[TestFixture]
public class TemplateTranslationFillerTests
{
    private static OperationDataResult<string> Ok(string text, string target) => new(true, "", $"[{target}] {text}");

    private static OperationDataResult<string> Fail() => new(false, "Translate failed (403)");

    [Test]
    public async Task Fill_NoTranslator_WritesDanishForEveryLanguage()
    {
        // No translator: every answer is null, which the filler turns into the Danish text for a new row.
        var translator = new TemplateTextTranslator(null, NullLogger.Instance);

        Assert.That(await translator.TranslateAsync("Tjek", "en-US"), Is.Null);
        Assert.That(await translator.TranslateAsync("Tjek", "de-DE"), Is.Null);
        Assert.That(translator.Stopped, Is.False);
    }

    [Test]
    public async Task Fill_StopsAfterTwoFailures()
    {
        var calls = new List<string>();
        var translator = new TemplateTextTranslator((text, _) =>
        {
            calls.Add(text);
            return Task.FromResult(Fail());
        }, NullLogger.Instance);

        Assert.That(await translator.TranslateAsync("et", "en-US"), Is.Null);
        Assert.That(await translator.TranslateAsync("to", "en-US"), Is.Null);
        Assert.That(translator.Stopped, Is.True);
        Assert.That(await translator.TranslateAsync("tre", "en-US"), Is.Null);

        Assert.That(calls, Is.EqualTo(new[] { "et", "to" }), "the third text is not sent");
    }

    [Test]
    public async Task Fill_AThrowingTranslator_StopsAtOnce()
    {
        var calls = 0;
        var translator = new TemplateTextTranslator((_, _) =>
        {
            calls++;
            throw new HttpRequestException("down");
        }, NullLogger.Instance);

        Assert.That(await translator.TranslateAsync("et", "en-US"), Is.Null);
        Assert.That(await translator.TranslateAsync("to", "en-US"), Is.Null);

        Assert.That(calls, Is.EqualTo(1));
        Assert.That(translator.Stopped, Is.True);
    }

    [Test]
    public async Task Fill_ASuccessResetsTheFailureCount()
    {
        var translator = new TemplateTextTranslator(
            (text, target) => Task.FromResult(text == "dårlig" ? Fail() : Ok(text, target)), NullLogger.Instance);

        await translator.TranslateAsync("dårlig", "xx");
        await translator.TranslateAsync("god", "en-US");
        await translator.TranslateAsync("dårlig", "yy");

        Assert.That(translator.Stopped, Is.False);
    }

    [Test]
    public async Task Fill_SameTextTwice_CallsTranslatorOnce()
    {
        var calls = 0;
        var translator = new TemplateTextTranslator((text, target) =>
        {
            calls++;
            return Task.FromResult(Ok(text, target));
        }, NullLogger.Instance);

        var first = await translator.TranslateAsync("Tjek", "en-US");
        var second = await translator.TranslateAsync("Tjek", "en-US");
        await translator.TranslateAsync("Tjek", "de-DE");

        Assert.That(first, Is.EqualTo("[en-US] Tjek"));
        Assert.That(second, Is.EqualTo(first));
        Assert.That(calls, Is.EqualTo(2), "once per text and target");
    }

    [Test]
    public void Fill_IsNotRegisteredInAnyExistingPath()
    {
        // TaskTranslationFiller is unchanged and does not know the template filler.
        var constructorTypes = typeof(TaskTranslationFiller).GetConstructors()
            .SelectMany(c => c.GetParameters().Select(p => p.ParameterType));
        Assert.That(constructorTypes, Does.Not.Contain(typeof(ITemplateTranslationFiller)));
        Assert.That(typeof(TaskTranslationFiller).GetInterfaces(), Does.Not.Contain(typeof(ITemplateTranslationFiller)));
        Assert.That(typeof(TemplateTranslationFiller).GetInterfaces(), Does.Not.Contain(typeof(ITaskTranslationFiller)));
        Assert.That(typeof(ITemplateTranslationFiller).GetMethods().Select(m => m.Name), Is.EqualTo(new[] { "FillAsync" }));
    }
}
