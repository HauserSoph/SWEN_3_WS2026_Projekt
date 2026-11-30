import { ChangeDetectorRef, Component, inject, OnInit, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { FormsModule } from '@angular/forms';
import { DatePipe } from '@angular/common';
import { finalize } from 'rxjs';
import { DocumentApiService } from './document-api.service';
import { apiErrorMessage } from './api-error-message';
import { Document, DocumentNote } from './document.models';

@Component({
    selector: 'app-document-detail',
    imports: [RouterLink, FormsModule, DatePipe],
    template: `
        @let document = loadedDocument();
        <h2>Dokumentdetails</h2>
        @if (loading()) {
            <p>Dokument wird geladen …</p>
        } @else if (document) {
            <dl>
                <dt>ID</dt>
                <dd>{{ document.id }}</dd>
                <dt>Titel</dt>
                <dd>{{ document.title }}</dd>
                <dt>Dateiname</dt>
                <dd>{{ document.fileName }}</dd>
                <dt>Erstellt</dt>
                <dd>{{ document.createdAt | date:'dd.MM.yyyy HH:mm' }}</dd>
                @if (document.ocrStatus !== 'NotRequested') {
                    <dt>Texterkennung</dt>
                    <dd>
                        @switch (document.ocrStatus) {
                            @case ('Pending') { Ausstehend }
                            @case ('Done') { Abgeschlossen }
                            @case ('Failed') { Fehlgeschlagen }
                        }
                        @if (document.ocrStatus === 'Pending') {
                            <button type="button" (click)="refreshOcrStatus()" [disabled]="saving">Status aktualisieren</button>
                        }
                        @if (document.ocrStatus === 'Failed') {
                            <button type="button" (click)="retryOcr()" [disabled]="saving">Erneut starten</button>
                        }
                    </dd>
                }
            </dl>

            @if (document.ocrStatus === 'Done' || document.ocrStatus === 'NotRequested') {
                <h3>OCR-Text</h3>
                @if (ocrText === null) {
                    <button type="button" (click)="loadOcrText(document.id)" [disabled]="loadingOcrText">
                        {{ loadingOcrText ? 'Wird geladen …' : 'OCR-Text anzeigen' }}
                    </button>
                } @else {
                    @if (ocrText.trim()) {
                        <pre style="white-space: pre-wrap; overflow-wrap: anywhere">{{ ocrText }}</pre>
                    } @else {
                        <p>Die Texterkennung hat keinen Text gefunden.</p>
                    }
                    <a [href]="api.ocrTextUrl(document.id)">Als TXT herunterladen</a>
                }
                @if (ocrTextError) {
                    <p role="alert">{{ ocrTextError }}</p>
                }
            }

            <h3>Metadaten bearbeiten</h3>
            <form (ngSubmit)="updateDocument()" novalidate>
                <p>
                    <label for="title">Titel (maximal 200 Zeichen)</label><br>
                    <input id="title" name="title" type="text" [(ngModel)]="title" required maxlength="200">
                </p>
                <p>
                    <label for="fileName">Dateiname (maximal 255 Zeichen)</label><br>
                    <input id="fileName" name="fileName" type="text" [(ngModel)]="fileName" required maxlength="255">
                </p>
                <button type="submit" [disabled]="saving">Änderungen speichern</button>
                <button type="button" (click)="deleteDocument()" [disabled]="saving">Dokument löschen</button>
            </form>

            <h3>Notizen</h3>
            @if (notes.length === 0) {
                <p>Es sind noch keine Notizen vorhanden.</p>
            } @else {
                <ul>
                    @for (note of notes; track note.id) {
                        <li>{{ note.text }} ({{ note.createdAt | date:'dd.MM.yyyy HH:mm' }})</li>
                    }
                </ul>
            }
            <form (ngSubmit)="addNote()" novalidate>
                <p>
                    <label for="noteText">Neue Notiz (maximal 2000 Zeichen)</label><br>
                    <textarea id="noteText" name="noteText" [(ngModel)]="noteText" required maxlength="2000"></textarea>
                </p>
                <button type="submit" [disabled]="savingNote">Notiz hinzufügen</button>
            </form>
        } @else {
            <p role="alert">{{ errorMessage || 'Dokument nicht gefunden.' }}</p>
        }

        @if (message) {
            <p role="status">{{ message }}</p>
        }
        @if (errorMessage && document) {
            <p role="alert">{{ errorMessage }}</p>
        }
        <a routerLink="/">Zurück zum Dashboard</a>
    `
})
export class DocumentDetailComponent implements OnInit {
    private readonly changes = inject(ChangeDetectorRef);
    private readonly route = inject(ActivatedRoute);
    private readonly router = inject(Router);
    protected readonly api = inject(DocumentApiService);
    ocrText: string | null = null;
    loadingOcrText = false;
    ocrTextError = '';
    readonly loadedDocument = signal<Document | null>(null);
    notes: DocumentNote[] = [];
    title = '';
    fileName = '';
    noteText = '';
    readonly loading = signal(true);
    saving = false;
    savingNote = false;
    message = '';
    errorMessage = '';

    ngOnInit(): void {
        const id = this.route.snapshot.paramMap.get('id');
        if (!id) {
            this.loading.set(false);
            this.errorMessage = 'Ungültige Dokument-ID.';
            return;
        }

        this.api.getDocument(id).subscribe({
            next: document => {
                this.loadedDocument.set(document);
                this.title = document.title;
                this.fileName = document.fileName;
                this.loading.set(false);
                this.loadNotes(id);
            },
            error: error => {
                this.errorMessage = apiErrorMessage(error, 'Dokument konnte nicht geladen werden.');
                this.loading.set(false);
            }
        });
    }

    loadOcrText(id: string): void {
        this.loadingOcrText = true;
        this.ocrTextError = '';
        this.api.getOcrText(id).pipe(finalize(() => this.changes.markForCheck())).subscribe({
            next: text => {
                this.ocrText = text;
                this.loadingOcrText = false;
            },
            error: error => {
                this.ocrTextError = error.status === 404
                    ? 'Für dieses Dokument ist kein OCR-Text verfügbar.'
                    : 'Der OCR-Text konnte nicht geladen werden.';
                this.loadingOcrText = false;
            }
        });
    }

    private loadNotes(documentId: string): void {
        this.api.getNotes(documentId).pipe(finalize(() => this.changes.markForCheck())).subscribe({
            next: notes => this.notes = notes,
            error: error => this.errorMessage = apiErrorMessage(error, 'Notizen konnten nicht geladen werden.')
        });
    }

    updateDocument(): void {
        const document = this.loadedDocument();
        if (!document || !this.title.trim() || !this.fileName.trim()) {
            this.errorMessage = 'Titel und Dateiname sind erforderlich.';
            return;
        }
        if (this.title.length > 200 || this.fileName.length > 255) {
            this.errorMessage = 'Titel oder Dateiname überschreitet die erlaubte Länge.';
            return;
        }

        this.saving = true;
        this.message = '';
        this.errorMessage = '';
        this.api.updateDocument(document.id, {
            title: this.title.trim(),
            fileName: this.fileName.trim()
        }).pipe(finalize(() => this.changes.markForCheck())).subscribe({
            next: document => {
                this.loadedDocument.set(document);
                this.title = document.title;
                this.fileName = document.fileName;
                this.message = 'Änderungen wurden gespeichert.';
                this.saving = false;
            },
            error: error => {
                this.errorMessage = apiErrorMessage(error, 'Änderungen konnten nicht gespeichert werden.');
                this.saving = false;
            }
        });
    }

    refreshOcrStatus(): void {
        const document = this.loadedDocument();
        if (document) {
            this.updateOcrStatus(false, document.id);
        }
    }

    retryOcr(): void {
        const document = this.loadedDocument();
        if (document) {
            this.updateOcrStatus(true, document.id);
        }
    }

    private updateOcrStatus(retry: boolean, id: string): void {
        this.saving = true;
        this.errorMessage = '';
        const request = retry ? this.api.retryOcr(id) : this.api.getDocument(id);
        request.pipe(finalize(() => this.changes.markForCheck())).subscribe({
            next: document => {
                this.loadedDocument.set(document);
                this.saving = false;
            },
            error: error => {
                this.errorMessage = apiErrorMessage(error, 'Texterkennung konnte nicht aktualisiert werden.');
                this.saving = false;
            }
        });
    }

    deleteDocument(): void {
        const document = this.loadedDocument();
        if (!document) {
            return;
        }
        this.saving = true;
        this.errorMessage = '';
        this.api.deleteDocument(document.id).pipe(finalize(() => this.changes.markForCheck())).subscribe({
            next: () => this.router.navigateByUrl('/'),
            error: error => {
                this.errorMessage = apiErrorMessage(error, 'Dokument konnte nicht gelöscht werden.');
                this.saving = false;
            }
        });
    }

    addNote(): void {
        const document = this.loadedDocument();
        if (!document || !this.noteText.trim()) {
            this.errorMessage = 'Der Notiztext ist erforderlich.';
            return;
        }
        if (this.noteText.length > 2000) {
            this.errorMessage = 'Der Notiztext darf höchstens 2000 Zeichen haben.';
            return;
        }

        this.savingNote = true;
        this.errorMessage = '';
        this.api.addNote(document.id, { text: this.noteText.trim() }).pipe(finalize(() => this.changes.markForCheck())).subscribe({
            next: note => {
                this.notes = [...this.notes, note];
                this.noteText = '';
                this.message = 'Notiz wurde hinzugefügt.';
                this.savingNote = false;
            },
            error: error => {
                this.errorMessage = apiErrorMessage(error, 'Notiz konnte nicht hinzugefügt werden.');
                this.savingNote = false;
            }
        });
    }
}
