// Copyright (c) 2007 - 2022 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.
namespace BackendConfiguration.Pn.Services.WordService;

using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using HtmlToOpenXml;
using System;
using System.IO;

public class WordProcessor : IDisposable
{
    // Document
    private readonly WordprocessingDocument _wordProcessingDocument;

    public WordProcessor(string filepath)
    {
        _wordProcessingDocument = WordprocessingDocument.Open(filepath, true);
    }

    public WordProcessor(Stream stream)
    {
        _wordProcessingDocument = WordprocessingDocument.Open(stream, true);
    }

    /// <summary>
    /// Adds the HTML.
    /// </summary>
    /// <param name="html">The HTML.</param>
    /// <param name="margin">the margin in number. if you need in 5 mm margin, you need 5 multiply 56.8 and get 284. take 284 in this variable</param>
    public void AddHtml(string html, int? margin = null)
    {
        var mainPart = _wordProcessingDocument.MainDocumentPart;
        if (mainPart == null)
        {
            mainPart = _wordProcessingDocument.AddMainDocumentPart();
            new Document(new Body()).Save(mainPart);
        }

        var converter = new HtmlConverter(mainPart);
        converter.ParseBody(html);
        if (margin != null)
        {
            SectionProperties sectionProps = new SectionProperties();
            var marginUint = uint.Parse(margin.Value.ToString());
            PageMargin pageMargin = new PageMargin
            {
                Top = margin, Right = marginUint, Bottom = margin, Left = marginUint, Header = 720U, Footer = 720U,
                Gutter = 0U
            };
            sectionProps.Append(pageMargin);
            mainPart.Document.Body!.Append(sectionProps);
        }

        mainPart.Document.Save();
    }

    public void Dispose()
    {
        _wordProcessingDocument.Save();
        _wordProcessingDocument.Dispose();
    }
}