const THROW_BOUNDARY_TYPES = new Set([
  'FunctionDeclaration',
  'FunctionExpression',
  'ArrowFunctionExpression',
  'CatchClause',
  'ClassDeclaration',
  'ClassExpression',
]);

/**
 * Checks whether a catch block contains a direct `throw` statement owned by
 * that catch block (ignoring throws inside nested functions, classes, or catches).
 *
 * @param {import('estree').Node} root
 * @param {Record<string, readonly string[]>} visitorKeys
 */
function containsDirectThrow(root, visitorKeys) {
  const stack = [root];

  while (stack.length > 0) {
    const current = stack.pop();
    if (!current || typeof current.type !== 'string') {
      continue;
    }

    if (current.type === 'ThrowStatement') {
      return true;
    }

    if (current !== root && THROW_BOUNDARY_TYPES.has(current.type)) {
      continue;
    }

    const keys = visitorKeys[current.type] ?? [];
    for (const key of keys) {
      const child = current[key];
      if (Array.isArray(child)) {
        for (const item of child) {
          if (item && typeof item.type === 'string') {
            stack.push(item);
          }
        }
      } else if (child && typeof child.type === 'string') {
        stack.push(child);
      }
    }
  }

  return false;
}

/**
 * Rejects non-observing statements like `void err;` or bare `err;` that only
 * touch the binding to silence unused-variable checks.
 *
 * @param {import('estree').Identifier & { parent?: any }} identifier
 */
function isNonObservingReference(identifier) {
  const parent = identifier.parent;
  if (!parent) {
    return false;
  }

  if (parent.type === 'ExpressionStatement' && parent.expression === identifier) {
    return true;
  }

  if (
    parent.type === 'UnaryExpression' &&
    parent.operator === 'void' &&
    parent.argument === identifier &&
    parent.parent?.type === 'ExpressionStatement'
  ) {
    return true;
  }

  return false;
}

/**
 * Checks whether the catch block reads at least one identifier bound by `catch (...)`.
 *
 * @param {any} catchNode
 * @param {import('eslint').SourceCode} sourceCode
 */
function observesCaughtError(catchNode, sourceCode) {
  if (!catchNode.param) {
    return false;
  }

  const [bodyStart, bodyEnd] = catchNode.body.range;
  const variables = sourceCode.getDeclaredVariables(catchNode);

  for (const variable of variables) {
    for (const ref of variable.references) {
      if (!ref.isRead()) {
        continue;
      }

      const [refStart, refEnd] = ref.identifier.range;
      if (refStart < bodyStart || refEnd > bodyEnd) {
        continue;
      }

      if (!isNonObservingReference(ref.identifier)) {
        return true;
      }
    }
  }

  return false;
}

/** @type {import('eslint').Rule.RuleModule} */
export const noSilentCatchRule = {
  meta: {
    type: 'problem',
    docs: {
      description:
        'Disallow catch blocks that swallow exceptions without rethrowing or observing the caught error (FND001).',
    },
    schema: [],
    messages: {
      silentCatch:
        'Catch block swallows an exception without rethrowing or observing the caught error. Let the error propagate, wrap and rethrow it, return a typed error carrying the failure, or log/record the error before handling it.',
    },
  },
  create(context) {
    const { sourceCode } = context;

    return {
      CatchClause(node) {
        if (containsDirectThrow(node.body, sourceCode.visitorKeys)) {
          return;
        }

        if (node.body.body.length > 0 && observesCaughtError(node, sourceCode)) {
          return;
        }

        const catchToken = sourceCode.getFirstToken(node);
        context.report({
          node,
          loc: catchToken ? catchToken.loc : node.loc,
          messageId: 'silentCatch',
        });
      },
    };
  },
};

export const foundationsPlugin = {
  meta: {
    name: 'foundations',
  },
  rules: {
    'no-silent-catch': noSilentCatchRule,
  },
};
