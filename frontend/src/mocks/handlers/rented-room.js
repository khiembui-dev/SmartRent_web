import { find, tenancyContext } from '../engine.js';

export function isCurrentStay({ tenancy, resident }, today) {
  return tenancy.status === 'active' && tenancy.actualMoveIn && tenancy.actualMoveIn <= today
    && (!resident || (!resident.leftOn && resident.joinedOn <= today));
}

export function rentedRoom({ db }, { tenancy, resident }) {
  const moveInOn = resident?.joinedOn || tenancy.actualMoveIn;
  const { room, property } = tenancyContext(db, tenancy);
  const monthlyReadings = db.invoices
    .filter(i => i.tenancyId === tenancy.id && i.status === 'issued' && i.billingPeriodId
      && ['periodic', 'replacement'].includes(i.kind) && (!resident || i.serviceFrom >= moveInOn))
    .map(i => {
      const row = { month: find(db.billingPeriods, i.billingPeriodId).monthStart, electricity: [], water: [] };
      for (const segment of i.segments) {
        const kind = find(db.meters, segment.meterId)?.meterKind;
        if (kind === 'electricity' || kind === 'water') {
          row[kind].push({ start: segment.startValue, end: segment.endValue });
        }
      }
      return row;
    })
    .sort((a, b) => b.month.localeCompare(a.month));
  return {
    name: room.name, roomType: find(db.roomTypes, room.roomTypeId)?.name,
    areaM2: room.areaM2, capacity: room.capacity, floorLabel: room.floorLabel,
    description: room.description, rulesText: room.rulesText,
    amenities: room.amenityIds.map(id => find(db.amenities, id)).filter(Boolean),
    address: room.addressOverride || property.address, moveInOn, startsOn: tenancy.plannedMoveIn, monthlyReadings,
  };
}
