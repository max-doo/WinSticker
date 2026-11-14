//! WinSticker advanced query grammar, lowered to the engine's bounded OR-of-ANDs.

use super::ast::{Ast, FIELDS, ParseError, Term, terms_from_atom};
use super::dates::{Civil, civil_from_days, days_from_civil};
use fmf_contract::limits::{MAX_QUERY_GROUPS, MAX_QUERY_TERMS, MAX_REGEX_TERMS};

type Groups = Vec<Vec<Term>>;

pub(crate) fn parse(text: &str) -> Result<Ast, ParseError> {
    let mut parser = Parser {
        rest: text.trim(),
        depth: 0,
    };
    let groups = parser.and()?;
    if !parser.rest.is_empty() {
        return Err(ParseError::InvalidExpression);
    }
    if groups
        .iter()
        .flatten()
        .filter(|term| is_regex(term))
        .count()
        > MAX_REGEX_TERMS as usize
    {
        return Err(ParseError::TooManyRegexTerms(MAX_REGEX_TERMS));
    }
    Ok(Ast { groups })
}

fn is_regex(term: &Term) -> bool {
    match term {
        Term::Regex(_) => true,
        Term::Not(inner) => is_regex(inner),
        _ => false,
    }
}

struct Parser<'a> {
    rest: &'a str,
    depth: usize,
}

impl Parser<'_> {
    // Alternation binds more tightly than whitespace conjunction:
    // A|B C means (A or B) and C.
    fn and(&mut self) -> Result<Groups, ParseError> {
        let mut groups = self.or()?;
        loop {
            self.rest = self.rest.trim_start();
            if self.rest.is_empty() || self.rest.starts_with('>') {
                return Ok(groups);
            }
            groups = intersection(&groups, &self.or()?)?;
        }
    }

    fn or(&mut self) -> Result<Groups, ParseError> {
        let mut groups = self.factor()?;
        loop {
            self.rest = self.rest.trim_start();
            let Some(rest) = self.rest.strip_prefix('|') else {
                return Ok(groups);
            };
            self.rest = rest.trim_start();
            groups.extend(self.factor()?);
            bound(&groups)?;
        }
    }

    fn factor(&mut self) -> Result<Groups, ParseError> {
        self.rest = self.rest.trim_start();
        let mut negative = false;
        while let Some(rest) = self.rest.strip_prefix('!') {
            self.rest = rest.trim_start();
            negative = !negative;
        }
        let groups = if let Some(rest) = self.rest.strip_prefix('<') {
            if self.depth == 16 {
                return Err(ParseError::InvalidExpression);
            }
            self.rest = rest;
            self.depth += 1;
            let groups = self.and()?;
            self.depth -= 1;
            self.rest = self
                .rest
                .strip_prefix('>')
                .ok_or(ParseError::InvalidExpression)?;
            groups
        } else {
            let atom = self.atom()?;
            vec![local_term(atom)?]
        };
        if negative {
            negate(&groups)
        } else {
            Ok(groups)
        }
    }

    fn atom(&mut self) -> Result<&str, ParseError> {
        let mut quoted = false;
        let mut end = self.rest.len();
        for (offset, c) in self.rest.char_indices() {
            if c == '"' {
                quoted = !quoted;
            }
            if quoted {
                continue;
            }
            if c.is_whitespace()
                || c == '|'
                || (matches!(c, '<' | '>') && !self.rest[..offset].ends_with(':'))
            {
                end = offset;
                break;
            }
        }
        if quoted {
            return Err(ParseError::UnclosedQuote);
        }
        if end == 0 {
            return Err(ParseError::InvalidExpression);
        }
        let (atom, rest) = self.rest.split_at(end);
        self.rest = rest;
        Ok(atom)
    }
}

fn local_term(atom: &str) -> Result<Vec<Term>, ParseError> {
    if let Some((field, value)) = atom.split_once(':').filter(|_| !atom.starts_with('"')) {
        let field = field.to_ascii_lowercase();
        if field.len() == 1
            && field.as_bytes()[0].is_ascii_alphabetic()
            && (value.is_empty() || value.starts_with('\\'))
        {
            let path = if value.is_empty() {
                format!("{field}:\\")
            } else {
                atom.to_string()
            };
            return Ok(vec![Term::Path(path)]);
        }
        if !FIELDS.contains(&field.as_str()) {
            return Err(ParseError::UnsupportedField);
        }
        if field == "dm"
            && let Some((start, end)) = relative_dates(value)
        {
            return Ok(vec![Term::Mtime {
                start: Some(start),
                end: Some(end),
            }]);
        }
    }
    terms_from_atom(atom, false)
}

fn relative_dates(value: &str) -> Option<(Civil, Civil)> {
    #[cfg(windows)]
    let today = {
        use windows_sys::Win32::Foundation::SYSTEMTIME;
        use windows_sys::Win32::System::SystemInformation::GetLocalTime;
        let mut date = SYSTEMTIME::default();
        unsafe { GetLocalTime(&raw mut date) };
        Civil {
            y: date.wYear.into(),
            m: date.wMonth.into(),
            d: date.wDay.into(),
        }
    };
    #[cfg(not(windows))]
    let today = civil_from_days(
        std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .ok()?
            .as_secs() as i64
            / 86400,
    );
    let month = Civil { d: 1, ..today };
    let year = Civil { m: 1, ..month };
    match value.to_ascii_lowercase().as_str() {
        "today" => Some((today, today.next_day())),
        "yesterday" => Some((civil_from_days(days_from_civil(today) - 1), today)),
        "thismonth" => Some((month, month.first_of_next_month())),
        "thisyear" => Some((
            year,
            Civil {
                y: year.y + 1,
                ..year
            },
        )),
        _ => None,
    }
}

fn intersection(left: &Groups, right: &Groups) -> Result<Groups, ParseError> {
    if left.len() * right.len() > MAX_QUERY_GROUPS as usize {
        return Err(ParseError::TooManyGroups(MAX_QUERY_GROUPS));
    }
    let mut groups = Vec::new();
    for a in left {
        for b in right {
            groups.push(a.iter().chain(b).cloned().collect());
        }
    }
    bound(&groups)?;
    Ok(groups)
}

fn negate(groups: &Groups) -> Result<Groups, ParseError> {
    // De Morgan: each conjunction becomes a disjunction of its negated terms.
    let mut result = vec![Vec::new()];
    for group in groups {
        let choices = group
            .iter()
            .map(|term| {
                vec![match term {
                    Term::Not(inner) => *inner.clone(),
                    other => Term::Not(Box::new(other.clone())),
                }]
            })
            .collect();
        result = intersection(&result, &choices)?;
    }
    Ok(result)
}

fn bound(groups: &Groups) -> Result<(), ParseError> {
    if groups.len() > MAX_QUERY_GROUPS as usize {
        Err(ParseError::TooManyGroups(MAX_QUERY_GROUPS))
    } else if groups.iter().map(Vec::len).sum::<usize>() > MAX_QUERY_TERMS as usize {
        Err(ParseError::TooManyTerms(MAX_QUERY_TERMS))
    } else {
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn or_binds_before_and_and_angle_groups_can_override() {
        let name = |s: &str| Term::Name(s.into());
        assert_eq!(
            parse("a|b c").unwrap().groups,
            [vec![name("a"), name("c")], vec![name("b"), name("c")]]
        );
        assert_eq!(
            parse("<a b>|c").unwrap().groups,
            [vec![name("a"), name("b")], vec![name("c")]]
        );
        assert!(parse("!<a|b> D: dm:today").is_ok());
        assert!(matches!(
            parse("content:private"),
            Err(ParseError::UnsupportedField)
        ));
    }
}
