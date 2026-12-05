import { config } from "./config";

export class AdminApiError extends Error {
  constructor(message: string, readonly status: number) {
    super(message);
    this.name = "AdminApiError";
  }
}

export async function adminRequest<T>(
  accessToken: string,
  path: string,
  method = "GET",
  body?: unknown,
): Promise<T> {
  if (!accessToken) throw new AdminApiError("Sign in again to continue.", 401);

  const response = await fetch(`${config.apiBaseUrl}${path}`, {
    method,
    headers: {
      Authorization: `Bearer ${accessToken}`,
      ...(body === undefined ? {} : { "Content-Type": "application/json" }),
    },
    body: body === undefined ? undefined : JSON.stringify(body),
  });

  if (!response.ok) {
    let message = response.status === 403 ? "Your account is not permitted to perform this operation." : "The request could not be completed.";
    try {
      const problem = (await response.json()) as { title?: string; detail?: string };
      message = problem.detail ?? problem.title ?? message;
    } catch {
      // Keep the generic message when the server does not return Problem Details.
    }
    throw new AdminApiError(message, response.status);
  }

  if (response.status === 204 || response.status === 202) return undefined as T;
  return (await response.json()) as T;
}