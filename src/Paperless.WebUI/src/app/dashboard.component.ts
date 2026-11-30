import { Component, ElementRef, inject, OnInit, signal, viewChild } from '@angular/core';
import { RouterLink } from '@angular/router';
import { FormsModule } from '@angular/forms';
import { DocumentApiService } from './document-api.service';
import { apiErrorMessage } from './api-error-message';
import { Document } from './document.models';

// Die Dokumentübersicht und ein einfaches Upload-Formular anzeigen.
@Component({
    selector: 'app-dashboard',
    imports: [RouterLink, FormsModule],
    template: `
        <h2>Dashboard</h2>
        <form (ngSubmit)="searchDocuments()">
            <label for="search">Titel oder Dateiname</label>
            <input id="search" name="search" type="search" [(ngModel)]="search" maxlength="255">
            <button type="submit" [disabled]="loading() || saving()">Suchen</button>
        </form>
        <button type="button" (click)="loadDocuments()" [disabled]="loading() || saving()">Aktualisieren</button>
        @if (loading()) {
            <p>Dokumente werden geladen …</p>
        } @else if (documents().length === 0 && !errorMessage()) {
            <p>{{ activeSearch ? 'Keine passenden Dokumente gefunden.' : 'Es sind noch keine Dokumente vorhanden.' }}</p>
        } @else {
            <ul>
                @for (document of documents(); track document.id) {
                    <li>
                        <a [routerLink]="['/documents', document.id]">{{ document.title }}</a>
                        - {{ document.fileName }}
                    </li>
                }
            </ul>
        }

        @if (errorMessage()) {
            <p role="alert">{{ errorMessage() }}</p>
        }

        <h2>Dokument erstellen</h2>
        <form (ngSubmit)="createDocument()" novalidate>
            <p>
                <label for="title">Titel (maximal 200 Zeichen)</label><br>
                <input id="title" name="title" type="text" [(ngModel)]="title" required maxlength="200" [disabled]="saving()">
            </p>
            <p>
                <label for="fileName">Dateiname (maximal 255 Zeichen)</label><br>
                <input id="fileName" name="fileName" type="text" [(ngModel)]="fileName" [disabled]="saving()" [placeholder]="file?.name ?? ''" maxlength="255">
            </p>

            <p>
                <label for="file">PDF-Datei (optional, maximal 49 MiB)</label><br>
                <input #fileInput id="file" type="file" accept=".pdf,application/pdf" (change)="file = fileInput.files?.item(0) ?? null">
            </p>
            <button type="submit" [disabled]="saving() || loading()">Dokument erstellen</button>
        </form>
        <p role="status">{{ message }}</p>
    `
})
export class DashboardComponent implements OnInit {
    private readonly api = inject(DocumentApiService);
    private readonly fileInput = viewChild.required<ElementRef<HTMLInputElement>>('fileInput');
    documents = signal<Document[]>([]);
    loading = signal(true);
    saving = signal(false);
    errorMessage = signal('');

    // Die Eingaben und die Meldung für das Formular speichern
    title = '';
    fileName = '';
    file: File | null = null;
    search = '';
    activeSearch = '';
    message = '';

    ngOnInit(): void {
        this.loadDocuments();
    }

    searchDocuments(): void {
        this.activeSearch = this.search.trim();
        this.loadDocuments();
    }

    loadDocuments(): void {
        this.loading.set(true);
        this.errorMessage.set('');
        this.api.getDocuments(this.activeSearch).subscribe({
            next: documents => {
                this.documents.set(documents);
                this.loading.set(false);
            },
            error: error => {
                this.documents.set([]);
                this.errorMessage.set(apiErrorMessage(error, 'Dokumente konnten nicht geladen werden.'));
                this.loading.set(false);
            }
        });
    }

    createDocument(): void {
        if (this.saving() || this.loading()) {
            return;
        }
        this.message = '';
        this.errorMessage.set('');
        if (this.title.trim().length === 0 || this.title.trim().length > 200) {
            this.message = 'Bitte einen Titel mit 1 bis 200 Zeichen eingeben.';
            console.warn(this.message);
            return;
        }

        const fileName = this.fileName.trim() || this.file?.name.trim() || '';
        if (fileName.length === 0) {
            this.message = 'Bitte einen Dateinamen eingeben.';
            console.warn(this.message);
            return;
        }

        if (fileName.length > 255) {
            this.message = 'Der Dateiname darf höchstens 255 Zeichen haben.';
            console.warn(this.message);
            return;
        }

        if (this.file?.size === 0) {
            this.message = 'Bitte eine nicht leere PDF-Datei auswählen.';
            return;
        }

        if (this.file && this.file.size > 49 * 1024 * 1024) {
            this.message = 'Die Datei darf höchstens 49 MiB groß sein.';
            return;
        }

        this.saving.set(true);
        const request = this.file
            ? this.api.uploadDocument(this.title.trim(), this.file, fileName)
            : this.api.createDocument({ title: this.title.trim(), fileName });
        request.subscribe({
            next: document => {
                if (this.activeSearch) {
                    this.loadDocuments();
                } else {
                    this.documents.update(documents => [document, ...documents]);
                }
                this.title = '';
                this.fileName = '';
                this.file = null;
                this.fileInput().nativeElement.value = '';
                this.message = 'Dokument wurde erstellt.';
                this.saving.set(false);
            },
            error: error => {
                const fallback = this.file ? 'Die PDF konnte nicht hochgeladen werden.' : 'Dokument konnte nicht erstellt werden.';
                this.errorMessage.set(apiErrorMessage(error, fallback));
                this.saving.set(false);
            }
        });
    }
}
