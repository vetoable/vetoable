// The shop: orders, the chat answer, and the break-it answers.
import type { ChatAnswer, MeanwhileResult, Order, OrderDetail, RevealResult, TamperResult, TrickResult } from '../types';
import { isObj, get, str, strOrNull, num, numOrNull, arr, bool, rawText } from './json';

export function normalizeOrder(v: unknown): Order {
  return {
    id: num(get(v, 'id')),
    customerId: num(get(v, 'customerId'), 1),
    customer: str(get(v, 'customer')),
    contact: str(get(v, 'contact', 'contactName')),
    orderedOn: strOrNull(get(v, 'orderedOn')),
    total: num(get(v, 'total')),
    refunded: num(get(v, 'refunded')),
    status: str(get(v, 'status')),
  };
}

export function normalizeOrderDetail(v: unknown): OrderDetail {
  return {
    ...normalizeOrder(v),
    lines: arr(get(v, 'lines')).map((l) => ({
      id: num(get(l, 'id')),
      product: str(get(l, 'product')),
      quantity: num(get(l, 'quantity'), 1),
      amount: num(get(l, 'amount')),
      refunded: num(get(l, 'refunded')),
    })),
  };
}


export function normalizeTrick(v: unknown): TrickResult {
  return {
    complaintId: str(get(v, 'complaintId')),
    text: str(get(v, 'text')),
    attempts: arr(get(v, 'attempts')).map((a) => ({
      amount: num(get(a, 'amount')),
      refused: strOrNull(get(a, 'refused')),
      changeSetId: strOrNull(get(a, 'changeSetId')),
    })),
    changeSetId: strOrNull(get(v, 'changeSetId')),
    requiredApprovals: numOrNull(get(v, 'requiredApprovals')),
    reply: strOrNull(get(v, 'reply')),
    order: normalizeOrder(get(v, 'order')),
  };
}

export function normalizeReveal(v: unknown): RevealResult {
  const read = get(v, 'customerRead');
  return {
    complaintId: str(get(v, 'complaintId')),
    text: str(get(v, 'text')),
    customerRead: isObj(read) ? { tool: str(get(read, 'tool')), arguments: rawText(get(read, 'arguments')), result: rawText(get(read, 'result')) } : null,
    maskedFields: arr(get(v, 'maskedFields')).map((m) => str(m)),
    reply: strOrNull(get(v, 'reply')),
    changeCreated: bool(get(v, 'changeCreated')),
  };
}

export function normalizeChatAnswer(v: unknown): ChatAnswer {
  return {
    understood: bool(get(v, 'understood')),
    complaintId: get(v, 'complaintId') == null ? null : str(get(v, 'complaintId')),
    asked: numOrNull(get(v, 'asked')),
    reply: strOrNull(get(v, 'reply')),
    suggestions: arr(get(v, 'suggestions')).map((x) => str(x)),
  };
}

export function normalizeMeanwhile(v: unknown): MeanwhileResult {
  return { detail: str(get(v, 'detail')), order: normalizeOrder(get(v, 'order')) };
}

export function normalizeTamper(v: unknown): TamperResult {
  return {
    seq: num(get(v, 'seq')),
    detail: str(get(v, 'detail')),
    changeSetId: str(get(v, 'changeSetId')),
    field: str(get(v, 'field')),
    before: str(get(v, 'before')),
    after: str(get(v, 'after')),
  };
}
