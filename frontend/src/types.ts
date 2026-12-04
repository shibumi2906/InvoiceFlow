export const roles = ["Operator", "Approver", "Administrator"] as const;
export type Role = typeof roles[number];
export const statuses = ["Uploaded", "Extracting", "ExtractionFailed", "NeedsReview", "PendingApproval", "Approved"] as const;
export type Status = typeof statuses[number];
export const statusTitles: Record<Status, string> = {
  Uploaded: "Queued", Extracting: "Extracting", ExtractionFailed: "Extraction failed",
  NeedsReview: "Needs review", PendingApproval: "Pending approval", Approved: "Approved",
};

export interface Page<T> { items: T[]; page: number; pageSize: number; totalCount: number }
export interface ValidationIssue { path: string; code: string; message: string; severity: "error" | "warning" }
export interface Problem {
  title?: string; code?: string; traceId?: string; errors?: ValidationIssue[];
  existingInvoiceId?: string; currentVersion?: string; candidateIds?: string[];
}

export interface InvoiceSummary {
  id: string; supplierId: string | null; supplierName: string | null; invoiceNumber: string | null;
  invoiceDate: string | null; currency: string | null; grossAmount: string | null; status: Status;
  uploadedAt: string; uploadedBy: string; version: string; hasBlockingIssues: boolean; hasUnresolvedDuplicates: boolean;
}
export interface InvoiceLine {
  description: string | null; quantity: string | null; unitPrice: string | null;
  discountAmount: string | null; netAmount: string | null; taxAmount: string | null;
}
export interface Suggestion {
  supplierName: string | null; supplierTaxId: string | null; invoiceNumber: string | null;
  invoiceDate: string | null; dueDate: string | null; currency: string | null;
  netAmount: string | number | null; taxAmount: string | number | null; grossAmount: string | number | null;
  lines: Array<{ [K in keyof InvoiceLine]: InvoiceLine[K] | number }>; uncertainFields: string[];
}
export interface InvoiceDetail extends InvoiceSummary {
  dueDate: string | null; netAmount: string | null; taxAmount: string | null;
  lines: InvoiceLine[]; reconcileLineTotals: boolean; reconciliationComment: string | null;
  file: { name: string; contentType: string; sizeBytes: number };
  validationIssues: ValidationIssue[];
  duplicateCandidates: Array<{ id: string; otherInvoiceId: string; matchType: "SupplierAndNumber" | "Likely";
    status: "Unresolved" | "Distinct"; comment: string | null; blocksSubmission: boolean }>;
  latestExtraction: { attemptCount: number; failureCode: string | null; finishedAt: string | null;
    suggestion: Suggestion | null; supplierSuggestions: Array<{ id: string; name: string; matchType: string }> } | null;
  approvalHistory: Array<{ decision: string; actorId: string; comment: string | null; occurredAt: string }>;
}
export interface Supplier {
  id: string; name: string; country: string | null; taxId: string | null;
  email: string | null; phone: string | null; version: string;
}
export interface DirectoryUser { id: string; email: string; isActive: boolean; roles: Role[] }
export interface AuditEvent {
  id: string; occurredAt: string; actorId: string | null; actorType: string; action: string;
  entityType: string; entityId: string; changes: unknown;
}
export interface DashboardTotals {
  total: number; byStatus: Record<Status, number>; withBlockingIssues: number; withUnresolvedDuplicates: number;
}
