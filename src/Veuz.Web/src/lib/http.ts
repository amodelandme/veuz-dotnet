interface ProblemDetails {
  title?: string;
  detail?: string;
}

/** Reads an RFC 7807 Problem Details error message from a failed HTTP response. */
export async function readErrorMessage(response: Response, fallback: string): Promise<string> {
  try {
    const body = (await response.json()) as ProblemDetails;
    if (body.detail) {
      return body.title ? `${body.title} ${body.detail}` : body.detail;
    }
    if (body.title) {
      return body.title;
    }
  } catch {
    // Non-JSON response.
  }
  return `${fallback} (HTTP ${response.status}).`;
}
