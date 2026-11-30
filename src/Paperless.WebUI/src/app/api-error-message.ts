import { HttpErrorResponse } from '@angular/common/http';
import { ProblemDetails } from './document.models';

export function apiErrorMessage(error: unknown, fallback: string): string {
    if (!(error instanceof HttpErrorResponse)) {
        return fallback;
    }

    if (error.status === 0) {
        return 'Die API ist nicht erreichbar. Bitte Verbindung und Containerstatus prüfen.';
    }

    const problem = error.error as ProblemDetails | null;
    switch (error.status) {
        case 413:
            return 'Die PDF ist zu groß. Bitte wähle eine Datei mit höchstens 49 MiB aus.';
        case 415:
            return 'Dieses Dateiformat wird nicht unterstützt. Bitte wähle eine PDF-Datei aus.';
        case 502:
            return 'Die Weboberfläche kann die API gerade nicht erreichen. Bitte versuche es erneut.';
        case 503:
            if (problem?.title === 'Document storage unavailable') {
                return 'Der Dateispeicher (MinIO) ist gerade nicht erreichbar. Bitte versuche es erneut.';
            }
            if (problem?.title === 'Upload queue unavailable') {
                return 'Die Upload-Warteschlange (RabbitMQ) ist gerade nicht erreichbar. Bitte versuche es erneut.';
            }
            if (problem?.title === 'Search unavailable') {
                return 'Die Suche ist gerade nicht verfügbar. Bitte versuche es erneut.';
            }
            return 'Der Server ist gerade nicht verfügbar. Bitte versuche es erneut.';
        case 504:
            return 'Die API hat nicht rechtzeitig geantwortet. Bitte versuche es erneut.';
    }

    if (error.status === 400) {
        return problem?.detail ?? problem?.title ?? 'Die eingegebenen Daten sind ungültig.';
    }
    if (error.status === 404) {
        return problem?.detail ?? problem?.title ?? 'Das angeforderte Dokument wurde nicht gefunden.';
    }

    return problem?.detail ?? `${fallback} (HTTP ${error.status})`;
}
