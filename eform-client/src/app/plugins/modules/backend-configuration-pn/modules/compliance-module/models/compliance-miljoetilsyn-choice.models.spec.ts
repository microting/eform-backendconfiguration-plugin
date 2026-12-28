import {describe, expect, it} from 'vitest';
import {choiceOf, choiceValue} from './compliance-miljoetilsyn.models';

describe('Miljøtilsyn step 3 choices (E4)', () => {
  it('choiceValue reads a template, "Ingen skabelon", or the given standard', () => {
    expect(choiceValue({controlTemplateId: 3, noTemplate: false}, 'standard')).toBe(3);
    expect(choiceValue({controlTemplateId: null, noTemplate: true}, 7)).toBe('none');
    expect(choiceValue({controlTemplateId: null, noTemplate: false}, 7)).toBe(7);
    expect(choiceValue(undefined, 'standard')).toBe('standard');
  });

  it('choiceOf writes them back', () => {
    expect(choiceOf(11, 3)).toEqual({setTemplateId: 11, controlTemplateId: 3, noTemplate: false});
    expect(choiceOf(11, 'none')).toEqual({setTemplateId: 11, controlTemplateId: null, noTemplate: true});
    expect(choiceOf(11, 'standard')).toEqual({setTemplateId: 11, controlTemplateId: null, noTemplate: false});
  });
});
