import {describe, expect, it} from 'vitest';
import {
  APP_LANGUAGES,
  languageLabel,
  languageShortCode,
  propertyTownGroups,
  workerLanguageOptions,
} from './compliance-workers.models';

describe('P2: languages and the property picker', () => {
  it('shortens an SDK code to the chip code', () => {
    expect(languageShortCode('uk-UA')).toBe('uk');
    expect(languageShortCode('en-US')).toBe('en');
    expect(languageShortCode('da')).toBe('da');
    expect(languageShortCode(null)).toBe('');
  });

  it('offers Dansk, Engelsk and Ukrainsk first, then other active languages, then the current one', () => {
    const options = workerLanguageOptions(
      [{languageCode: 'da', name: 'Dansk'}, {languageCode: 'de-DE', name: 'Deutsch'}], 'pl-PL');

    expect(options.map(o => o.languageCode)).toEqual(['da', 'en-US', 'uk-UA', 'de-DE', 'pl-PL']);
    expect(options.slice(0, 3)).toEqual([...APP_LANGUAGES]);
    expect(options.at(-1)).toEqual({languageCode: 'pl-PL', name: 'pl-PL'});
  });

  it('adds no duplicate for a current language that is offered already', () => {
    expect(workerLanguageOptions([], 'uk-UA').map(o => o.languageCode)).toEqual(['da', 'en-US', 'uk-UA']);
  });

  it('labels a known code by its key and an unknown one by the code', () => {
    const options = workerLanguageOptions([]);
    expect(languageLabel(options, 'uk-UA')).toBe('Compliance workers: Ukrainian');
    expect(languageLabel(options, 'xx-XX')).toBe('xx-XX');
  });

  const properties = [
    {id: 1, name: 'Lerhøjgaard I/S', city: 'Bramming'},
    {id: 2, name: 'abc', city: null},
    {id: 3, name: 'Hedegård', city: 'Ølgod'},
    {id: 4, name: 'Bedriften I/S', city: '  '},
    {id: 5, name: 'Engly', city: 'Bramming'},
  ];

  it('groups by town in Danish order, the properties without a town last', () => {
    expect(propertyTownGroups(properties).map(g => [g.town, g.properties.map(p => p.id)])).toEqual([
      ['Bramming', [1, 5]],
      ['Ølgod', [3]],
      [null, [2, 4]],
    ]);
  });

  it('searches the name and the town, ignoring case', () => {
    expect(propertyTownGroups(properties, 'bram').flatMap(g => g.properties.map(p => p.id))).toEqual([1, 5]);
    expect(propertyTownGroups(properties, 'BEDRIFT').map(g => g.town)).toEqual([null]);
    expect(propertyTownGroups(properties, 'nothing')).toEqual([]);
  });
});
