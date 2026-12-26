import {
  ChemicalInventoryModel,
  ChemicalLabelKind,
  ChemicalLabelModel,
  ChemicalLocationModel,
  ChemicalPlacementModel,
  ChemicalRegisterEntryModel,
  ChemicalSdsDocumentModel,
  ChemicalStockEntryKind,
  ChemicalStockEntryModel,
  ChemicalStockEntryOrigin,
  ChemicalStockUnit,
} from '../../../models';

/**
 * Test data builders for the W1/W2 specs (helper, page, page template, side panel). Not exported from the
 * helpers barrel: production code never imports them. A model change touches only this file.
 */

export function entry(id: number, name: string, partial: Partial<ChemicalRegisterEntryModel> = {}): ChemicalRegisterEntryModel {
  return {
    chemicalId: id, name, registrationNo: `${id}-1`, status: 5, statusText: 'Produkt godkendt',
    salesDeadline: null, useAndPossessionDeadline: null, authorisationDate: null, authorisationExpirationDate: null,
    authorisationTerminationDate: null, hazardPictograms: ['GHS07'], signalWord: 2, signalWordText: 'Advarsel',
    hazardStatements: [], activeSubstances: [], authorisationHolder: 'Syngenta',
    products: [{productId: id * 10, name: `${name} 1 L`, barcode: '', sdsFileName: `sds${id}`, sdsChecksum: `sds${id}`}],
    updatedAt: '2026-09-01T00:00:00', ...partial,
  };
}

export function placement(id: number, locationId: number, chemicalId: number, partial: Partial<ChemicalPlacementModel> = {}): ChemicalPlacementModel {
  return {
    id, locationId, propertyId: 1, chemicalId, productId: null, placementNote: `Hylde ${id}`, registeredByUserId: 5,
    registeredByName: 'Jens Hansen', registeredAt: '2026-08-12T08:00:00', removedByUserId: null, removedByName: null,
    removedAt: null, removalReason: null, removalNote: null, movedFromPlacementId: null, balance: 0, unit: null,
    updatedAt: '2026-08-12T08:00:00', writeOffEntryId: null, ...partial,
  };
}

/** A stock entry as the server sends it: balanceAfter is the server's running balance (E-06). */
export function stockEntry(
  id: number, placementId: number, kind: ChemicalStockEntryKind, amount: number, at: string, balanceAfter: number,
  partial: Partial<ChemicalStockEntryModel> = {},
): ChemicalStockEntryModel {
  return {
    id, placementId, kind, containerSize: null, unit: ChemicalStockUnit.Kg, amount, containerCount: null,
    batchLot: null, note: null, byUserId: 5, byName: 'Jens Hansen', at, balanceAfter,
    origin: ChemicalStockEntryOrigin.Manual, counterpartPlacementId: null, ...partial,
  };
}

export function location(id: number, name: string, partial: Partial<ChemicalLocationModel> = {}): ChemicalLocationModel {
  return {
    id, propertyId: 1, name, description: '', photoFileName: null, sortOrder: id, archived: false, updatedAt: '',
    path: name, alsoUsedIn: [], ...partial,
  };
}

export function inventoryOf(parts: {
  propertyId?: number;
  stockEnabled?: boolean;
  locations?: ChemicalLocationModel[];
  placements?: ChemicalPlacementModel[];
  registerEntries?: ChemicalRegisterEntryModel[];
  stockEntries?: ChemicalStockEntryModel[];
} = {}): ChemicalInventoryModel {
  return {
    properties: [{propertyId: parts.propertyId ?? 1, name: 'Hovedgården', permissions: null, stockEnabled: !!parts.stockEnabled, callerWorkerId: null}],
    locations: parts.locations ?? [],
    placements: parts.placements ?? [],
    stockEntries: parts.stockEntries ?? [],
    registerEntries: parts.registerEntries ?? [],
    syncToken: '',
    full: true,
  };
}

/** A per-language SDS document; the file name is `md5<language>` unless the partial says otherwise. */
export function sdsDocument(language: string, partial: Partial<ChemicalSdsDocumentModel> = {}): ChemicalSdsDocumentModel {
  return {language, fileName: `md5${language}`, revisionDate: null, productName: '', ...partial};
}

/** A label document (kind Label, no packaging, no revision) unless the partial says otherwise. */
export function labelOf(partial: Partial<ChemicalLabelModel> = {}): ChemicalLabelModel {
  return {fileName: 'md5label', kind: ChemicalLabelKind.Label, packaging: '', revisionDate: null, revision: '', ...partial};
}
