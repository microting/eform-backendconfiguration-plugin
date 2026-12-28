/** GET miljoetilsyn/version (MiljoetilsynVersionModel.cs): the "Ny version N af Miljøtilsyn" banner on Program. */
export interface MiljoetilsynVersionModel {
  show: boolean;
  version: number;
  /** The Danish names of the templates the version added, in the set's order. */
  newTemplateNames: string[];
}
