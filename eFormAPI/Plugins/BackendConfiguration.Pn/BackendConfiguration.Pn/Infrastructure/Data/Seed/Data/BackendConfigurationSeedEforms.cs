// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Data.Seed.Data;

using System.Collections.Generic;

public static class BackendConfigurationSeedEforms
{
	public static List<KeyValuePair<string, List<string>>> GetForms()
	{
		var theList = new List<KeyValuePair<string, List<string>>>();

		var headers = new List<string> {"05.Halebid", ""};
		var item = new KeyValuePair<string, List<string>>("05. Halebid og risikovurdering", headers);
		theList.Add(item);

		headers = ["", "", ""];
		item = new KeyValuePair<string, List<string>>("03. Kontrol flydelag", headers);
		theList.Add(item);

		headers = ["", "", ""];
		item = new KeyValuePair<string, List<string>>("01. Ny opgave", headers);
		theList.Add(item);
		headers = ["", "", ""];
		item = new KeyValuePair<string, List<string>>("02. Igangværende opgave", headers);
		theList.Add(item);

		headers = ["", "", ""];
		item = new KeyValuePair<string, List<string>>("00. Info boks", headers);
		theList.Add(item);

		headers = ["", "", ""];
		item = new KeyValuePair<string, List<string>>("Kvittering", headers);
		theList.Add(item);

		headers = ["", "", ""];
		item = new KeyValuePair<string, List<string>>("01. Standard", headers);
		theList.Add(item);

		headers = ["", "", ""];
		item = new KeyValuePair<string, List<string>>("02. Flydelag beholder", headers);
		theList.Add(item);

		headers = ["", "", ""];
		item = new KeyValuePair<string, List<string>>("03. Konstruktion beholder", headers);
		theList.Add(item);

		headers = ["", "", ""];
		item = new KeyValuePair<string, List<string>>("04. Aktivitet beholder", headers);
		theList.Add(item);

		headers = ["", "", ""];
		item = new KeyValuePair<string, List<string>>("05. Kontrol telt", headers);
		theList.Add(item);

		headers = ["", "", ""];
		item = new KeyValuePair<string, List<string>>("06. Numerisk", headers);
		theList.Add(item);

		headers = ["", "", ""];
		item = new KeyValuePair<string, List<string>>("09. Medarbejder (APV-new)", headers);
		theList.Add(item);

		headers = ["", "", ""];
		item = new KeyValuePair<string, List<string>>("10. Anhugningsgrej (APV)", headers);
		theList.Add(item);

		headers = ["", "", ""];
		item = new KeyValuePair<string, List<string>>("11. Brandslukkere (APV)", headers);
		theList.Add(item);

		headers = ["", "", ""];
		item = new KeyValuePair<string, List<string>>("12. Elværktøj (APV)", headers);
		theList.Add(item);

		headers = ["", "", ""];
		item = new KeyValuePair<string, List<string>>("14. Hejseredskaber og spil (APV)", headers);
		theList.Add(item);

		headers = ["", "", ""];
		item = new KeyValuePair<string, List<string>>("15. Løfteredskaber (APV)", headers);
		theList.Add(item);

		headers = ["", "", ""];
		item = new KeyValuePair<string, List<string>>("16. Maskiner (APV)", headers);
		theList.Add(item);

		headers = ["", "", ""];
		item = new KeyValuePair<string, List<string>>("17. Stiger (APV)", headers);
		theList.Add(item);

		return theList;
	}
}