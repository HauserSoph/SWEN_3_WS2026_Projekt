import { HttpClient } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { Observable } from 'rxjs';
import {
    CreateDocumentRequest,
    CreateNoteRequest,
    Document,
    DocumentNote,
    UpdateDocumentRequest
} from './document.models';

@Injectable({ providedIn: 'root' })
export class DocumentApiService {
    private readonly http = inject(HttpClient);
    private readonly documentsUrl = '/api/documents';

    getDocuments(search = ''): Observable<Document[]> {
        return this.http.get<Document[]>(this.documentsUrl, { params: { search } });
    }

    getDocument(id: string): Observable<Document> {
        return this.http.get<Document>(`${this.documentsUrl}/${id}`, { timeout: 15000 });
    }

    createDocument(request: CreateDocumentRequest): Observable<Document> {
        return this.http.post<Document>(this.documentsUrl, request);
    }

    uploadDocument(title: string, file: File, fileName: string): Observable<Document> {
        const form = new FormData();
        form.append('title', title);
        form.append('fileName', fileName);
        form.append('file', file);
        return this.http.post<Document>(this.documentsUrl, form);
    }

    updateDocument(id: string, request: UpdateDocumentRequest): Observable<Document> {
        return this.http.put<Document>(`${this.documentsUrl}/${id}`, request);
    }

    ocrTextUrl(id: string): string {
        return `${this.documentsUrl}/${id}/ocr/text`;
    }

    getOcrText(id: string): Observable<string> {
        return this.http.get(this.ocrTextUrl(id), { responseType: 'text' });
    }

    retryOcr(id: string): Observable<Document> {
        return this.http.post<Document>(`${this.documentsUrl}/${id}/ocr/retry`, null);
    }

    deleteDocument(id: string): Observable<void> {
        return this.http.delete<void>(`${this.documentsUrl}/${id}`);
    }

    getNotes(documentId: string): Observable<DocumentNote[]> {
        return this.http.get<DocumentNote[]>(`${this.documentsUrl}/${documentId}/notes`);
    }

    addNote(documentId: string, request: CreateNoteRequest): Observable<DocumentNote> {
        return this.http.post<DocumentNote>(`${this.documentsUrl}/${documentId}/notes`, request);
    }
}
